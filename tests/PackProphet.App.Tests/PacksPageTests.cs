namespace PackProphet.App.Tests;

using PackProphet.Engine;
using PackProphet.Pages;

/// <summary>
/// The Which pack page, as an Answer page: it leads with a verdict rather than with controls, so
/// the controls are behind one button and what they are set to is said in the bar instead.
/// </summary>
public class PacksPageTests : AppHost
{
    /// <summary>
    /// The page with something to rank for.
    ///
    /// A brand-new profile collects nothing, so the target is already satisfied and the page
    /// correctly says so instead of ranking anything -- which is the right behaviour and the wrong
    /// fixture for every assertion here. Wanting one of each diamond gives it a question to answer.
    /// </summary>
    private async Task<IRenderedComponent<Packs>> PageAsync()
    {
        await ReadyAsync();

        var diamonds = new[] { "C", "U", "R", "RR" }
            .Select(Session.Index.Ladder.IndexOf)
            .Where(i => i is not null)
            .Select(i => i!.Value)
            .ToHashSet();

        Session.SetPlan(RarityPlan.Uniform(diamonds));

        var page = RenderComponent<Packs>();

        // The ranking is async and runs behind the busy indicator, so the first render is the page
        // without it -- every assertion here is about what the ranking produced.
        page.WaitForState(() => page.FindAll("tr.pack-row-click").Count > 0, TimeSpan.FromSeconds(10));

        return page;
    }

    private static string Flat(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();

    [Fact]
    public async Task A_series_can_be_given_its_own_target()
    {
        // Series are in the Target picker, and the chips under them used to edit the default
        // for every set, with no way to give the series a target of its own -- only a single
        // set could have one.
        var page = await PageAsync();
        page.Find("select[aria-label='Target']").Change("series:B");

        page.WaitForAssertion(() => Assert.Contains("Give Series B Its Own", Flat(page.Find(".plan-scope").TextContent)));
        page.FindAll(".plan-scope button").First(b => b.TextContent.Contains("Its Own")).Click();

        var series = Session.SetsInSeries("B");
        page.WaitForAssertion(() => Assert.All(series, set => Assert.True(Session.HasPlanOverride(set), set)));
        Assert.DoesNotContain(Session.SetsInSeries("A"), Session.HasPlanOverride);
        Assert.Contains("Series B only", Flat(page.Find(".plan-scope").TextContent));

        // And back, in one go.
        page.FindAll(".plan-scope button").First(b => b.TextContent.Contains("Default")).Click();
        page.WaitForAssertion(() => Assert.DoesNotContain(series, Session.HasPlanOverride));
    }

    [Fact]
    public async Task A_set_joining_a_series_takes_the_series_plan_rather_than_resetting_it()
    {
        // A new set arrives with no override, so the series reads as on the default. Giving it its
        // own again used to seed every set from the default, wiping the plan the rest still held.
        var page = await PageAsync();
        var series = Session.SetsInSeries("B");
        var custom = RarityPlan.Uniform([0], copies: 2);
        Session.SetPlan(custom, series);
        Session.ClearPlanOverrides([series[^1]]);

        page.Find("select[aria-label='Target']").Change("series:B");
        page.WaitForAssertion(() => Assert.Contains("Its Own", page.Find(".plan-scope").TextContent));
        page.FindAll(".plan-scope button").First(b => b.TextContent.Contains("Its Own")).Click();

        page.WaitForAssertion(() => Assert.All(series, set => Assert.Equal(2, Session.Plan(set).Copies(0))));
    }

    [Fact]
    public async Task A_sets_own_parallel_foil_count_and_the_default_do_not_move_each_other()
    {
        // The count was one global preference, so tapping the chip on A4b's own plan changed the
        // default plan with it, and the other way round.
        var page = await PageAsync();
        var target = page.FindAll("select[aria-label='Target'] option")
            .Select(o => o.GetAttribute("value")!).First(v => v.EndsWith("A4b"));

        void TapFoils() => page.FindAll(".rarity-chip").First(b => b.TextContent.Contains("Parallel Foils")).Click();
        int WantedInA4b() => Session.TargetProgress(["A4b"]).Wanted;

        page.Find("select[aria-label='Target']").Change(target);
        page.WaitForAssertion(() => Assert.Contains("Give A4b Its Own", Flat(page.Find(".plan-scope").TextContent)));
        page.FindAll(".plan-scope button").First(b => b.TextContent.Contains("Its Own")).Click();
        page.WaitForAssertion(() => Assert.Contains("A4b only", Flat(page.Find(".plan-scope").TextContent)));

        // One of each to two, to none.
        var withFoils = WantedInA4b();
        TapFoils();
        page.WaitForAssertion(() => Assert.Contains("Foils×2", Flat(page.Find(".subtitle").TextContent)));
        TapFoils();
        page.WaitForAssertion(() => Assert.DoesNotContain("Foils", page.Find(".subtitle").TextContent));
        var without = WantedInA4b();
        Assert.True(without < withFoils, $"A4b should have dropped its foils: {without} vs {withFoils}");
        Assert.Equal(1, Session.FoilCopies);

        page.Find("select[aria-label='Target']").Change("everything");
        page.WaitForAssertion(() => Assert.Contains("Foils", page.Find(".subtitle").TextContent));
        TapFoils();
        page.WaitForAssertion(() => Assert.Equal(2, Session.FoilCopies));
        Assert.Equal(without, WantedInA4b());

        // Handed back, the set follows the default again.
        Session.ClearPlanOverride("A4b");
        Assert.Equal(withFoils, WantedInA4b());
    }

    [Fact]
    public async Task A_series_shares_one_foil_count_and_a_copied_collection_keeps_it()
    {
        var page = await PageAsync();
        var series = Session.SetsInSeries("A");
        Assert.Contains("A4b", series);

        // Every set on its own plan, but one of them, with no foils to count, saved earlier at a
        // different default. The series still reads as one plan.
        Session.SetPlan(Session.Plan(), series);
        Session.SetFoilCopies(0, series);
        Session.SetFoilCopies(2, [series.First(s => !Session.FoilSets.Contains(s))]);

        page.Find("select[aria-label='Target']").Change("series:A");
        page.WaitForAssertion(() => Assert.Contains("Series A only", Flat(page.Find(".plan-scope").TextContent)));
        Assert.Equal("false", page.FindAll(".rarity-chip")
            .First(b => b.TextContent.Contains("Parallel Foils")).GetAttribute("aria-pressed"));

        // A set that joins later takes the series' count, not the default's.
        Session.ClearPlanOverrides([series[0]]);
        page.WaitForAssertion(() => Assert.Contains("Its Own", page.Find(".plan-scope").TextContent));
        page.FindAll(".plan-scope button").First(b => b.TextContent.Contains("Its Own")).Click();
        page.WaitForAssertion(() => Assert.All(series, set => Assert.Equal(0, Session.FoilCopiesFor(set))));

        var alt = Session.CreateProfile("Alt");
        Assert.Equal(0, Session.State.Profiles.First(p => p.Id == alt).Targets.PlanFor("A4b").Foils);
        Assert.Equal(1, Session.FoilCopies);
    }

    [Fact]
    public async Task A_sets_foils_count_everywhere_when_the_default_wants_none()
    {
        await PageAsync();
        foreach (var pack in Session.LimitedPacks) Session.SetLimitedPackAvailable(pack, true);
        Session.SetFoilCopies(0);
        Assert.DoesNotContain("Parallel Foils", RenderComponent<Trades>().Markup);
        Assert.DoesNotContain("Parallel Foils", RenderComponent<TradeBoard>().Markup);

        Session.SetPlan(Session.Plan(), "A4b");
        var withoutFoils = OneDiamondPrice();
        Session.SetFoilCopies(1, ["A4b"]);

        Assert.NotEqual(withoutFoils, OneDiamondPrice());
        Assert.Contains("Parallel Foils", RenderComponent<Trades>().Markup);
        Assert.Contains("Parallel Foils", RenderComponent<TradeBoard>().Markup);

        // Adding a collection does not switch to it, so the copy is read by its id.
        var copy = Session.DuplicateProfile(Session.Profile.Id);
        Assert.Equal(1, Session.State.Profiles.First(p => p.Id == copy).Targets.PlanFor("A4b").Foils);

        string OneDiamondPrice()
        {
            var page = RenderComponent<Packs>();
            page.WaitForState(() => page.FindAll("tr.pack-row-click").Count > 0, TimeSpan.FromSeconds(10));
            page.Find("select[aria-label='Target']").Change("A4b");
            page.WaitForAssertion(() => Assert.Contains("A4b only", page.Find(".subtitle").TextContent));
            page.Find("#tool-tab-advisor").Click();
            page.WaitForState(() => page.FindAll("#packs-tool tbody tr").Count > 0, TimeSpan.FromSeconds(10));
            return Flat(page.Find("#packs-tool tbody tr").TextContent);
        }
    }

    [Fact]
    public async Task The_page_stacks_no_bar_of_its_own_beyond_the_page_bar()
    {
        // It had two: a header, and a tools bar carrying the scope picker with the rarity plan and
        // the availability chips folded into a disclosure inside it. An Answer page gets no rail —
        // it leads with a verdict, not with content to browse — so the one group of controls it has
        // goes behind a button rather than standing up a strip for itself.
        var page = await PageAsync();

        Assert.Single(page.FindAll(".page-head"));
        Assert.Empty(page.FindAll(".page-tools"));
        Assert.Empty(page.FindAll(".grid-toolbar"));
    }

    [Fact]
    public async Task Everything_that_sets_what_is_ranked_is_in_one_sheet()
    {
        // Scope, rarity plan and availability are one kind of control: each changes what is being
        // ranked, so each changes every figure on the page. They belong together, and they were a
        // bar plus a fold inside it.
        var page = await PageAsync();

        var sheet = page.Find("#target-sheet");
        Assert.True(sheet.HasAttribute("popover"));

        // The scope picker, and the rarity chips that edit the plan.
        Assert.NotNull(sheet.QuerySelector("select"));
        Assert.NotEmpty(sheet.QuerySelectorAll(".rarity-chip, .chip-tog"));

        // Opened from the bar, and from nowhere else.
        var openers = page.FindAll("[popovertarget='target-sheet']").ToArray();
        Assert.NotEmpty(openers);
        Assert.NotNull(openers[0].Closest(".page-head"));

        // And no fold within the fold: the sheet is the disclosure now.
        Assert.Empty(sheet.QuerySelectorAll("details"));
    }

    [Fact]
    public async Task The_page_leads_with_a_verdict_about_the_best_pack()
    {
        // The ranking's first row IS the answer, and it was arriving as a tinted row in a table of
        // a dozen with the figure that matters under a column heading.
        var page = await PageAsync();

        var lead = page.Find(".verdict-lead");
        Assert.Contains("Open this next", lead.TextContent);

        // The same pack the table calls best, said at the top rather than found by reading down.
        var best = page.Find("tr.row-best .pack-name strong").TextContent.Trim();
        Assert.Equal(best, lead.QuerySelector(".name")!.TextContent.Trim());
    }

    [Fact]
    public async Task The_verdict_spends_the_arithmetic_in_words()
    {
        // The copy rule for an Answer page: a percentage is a number the reader has to convert
        // before acting on it, so the page converts it. And a rate becomes calendar time, which is
        // the figure that actually changes a decision -- nobody plans in packs.
        var page = await PageAsync();

        // Whitespace-collapsed: the sentence is wrapped across several lines of markup, so its
        // text content carries the indentation between them.
        var says = Flat(page.Find(".verdict-lead .says").TextContent);
        Assert.Contains("gives you a card you still need", says);

        // Agreement, both ways. "roughly 1 packs" and "About every pack" were both real.
        Assert.DoesNotContain("1 packs", says);
        Assert.DoesNotContain("About every pack", says);
        Assert.DoesNotContain("packs more", says);

        Assert.Contains("free packs a day", Flat(page.Find(".verdict-lead .then").TextContent));
    }

    [Fact]
    public async Task The_strip_has_one_box_per_card_in_the_pack()
    {
        // The strip's precondition is that the set of boxes is literal. A pack has five cards, so
        // there are five boxes -- the engine groups adjacent positions that share a distribution,
        // and the strip expands them back out, because "1st-3rd card" is an implementation detail
        // of how the rates are published rather than something a player sees.
        var page = await PageAsync();

        var slots = page.FindAll(".verdict-lead .box").ToArray();
        Assert.Equal(5, slots.Length);

        // Each one says which position it is, in order.
        var ordinals = slots.Select(s => s.QuerySelector(".lbl")!.TextContent.Trim()).ToArray();
        Assert.Equal(new[] { "1st", "2nd", "3rd", "4th", "5th" }, ordinals);

        // And every box is either live with a figure or dead with a dash — never blank, which
        // would read as data that failed to arrive rather than as a position that cannot help.
        Assert.All(slots, s =>
        {
            var fig = s.QuerySelector(".fig")!.TextContent.Trim();
            Assert.False(string.IsNullOrEmpty(fig));
            if (s.ClassList.Contains("dead")) Assert.Equal("\u2014", fig);
        });
    }

    [Fact]
    public async Task Tapping_a_ranked_row_promotes_that_pack_into_the_verdict()
    {
        // Comparing two packs should be reading one sentence twice, not reading across five
        // columns of a table.
        var page = await PageAsync();

        var rows = page.FindAll("tr.pack-row-click").ToArray();
        Assert.True(rows.Length > 1, "need a second pack to promote");

        var second = rows[1].QuerySelector(".pack-name strong")!.TextContent.Trim();
        Assert.NotEqual(second, page.Find(".verdict-lead .name").TextContent.Trim());

        await page.InvokeAsync(() => page.FindAll("tr.pack-row-click").ToArray()[1].Click());

        page.WaitForAssertion(() =>
            Assert.Equal(second, page.Find(".verdict-lead .name").TextContent.Trim()));

        // And it is no longer introduced as the one to open, because it is not the best one.
        Assert.DoesNotContain("Open this next", page.Find(".verdict-lead").TextContent);
    }

    /// <summary>
    /// A scoped ranking does not claim to be the pack to open next.
    ///
    /// "Open this next" is a statement about every pack in the game. Ranked against one set it is
    /// the best pack FOR THAT SET, and the best pack overall may be in a set this ranking never
    /// looked at -- so the label has to give way. The Progress page made this the common path:
    /// every panel on it links here scoped to one set, and twenty-one of those links all saying
    /// "open this next" would be twenty-one different answers to one question.
    /// </summary>
    [Fact]
    public async Task A_scoped_ranking_does_not_claim_to_be_the_next_pack_to_open()
    {
        var page = await PageAsync();

        // Everything: the ranking did look at every pack, so the claim is the page's to make.
        Assert.Contains("Open this next", page.Find(".verdict-lead").TextContent);

        var set = Session.Index.OpenableSets.First(
            s => Session.Odds.PriceablePacks.Any(p => p.StartsWith($"{s}:", StringComparison.Ordinal)));

        page.Find(".scope-pick").Change(set);

        page.WaitForAssertion(() =>
        {
            var lead = page.Find(".verdict-lead").TextContent;

            Assert.DoesNotContain("Open this next", lead);
            Assert.Contains("Best for this target", lead);
        }, TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task The_bar_says_what_the_ranking_is_of()
    {
        // Every figure on this page means something different once the scope or the plan changes,
        // and both now live behind a button. The subtitle is what keeps the ranking honest about
        // its own premise — it used to name the scope and leave the plan folded away under the
        // control that sets it.
        var page = await PageAsync();

        var subtitle = page.Find(".page-head .subtitle");
        Assert.False(string.IsNullOrWhiteSpace(subtitle.TextContent),
            "the bar must say what the ranking is of");

        // The plan is said here, not only inside the sheet: PlanSummary renders the copies wanted
        // per rarity, and it is the half of the premise that used to be invisible from the page.
        Assert.NotNull(subtitle.QuerySelector(".plan-summary, .glyphs"));
    }

    [Fact]
    public async Task A_redirect_is_the_one_thing_that_says_what_this_page_opens_on()
    {
        // "Which Pack" on a Progress panel, and "Rank Packs" on a chase list, carry the scope in
        // the query string. It applies on arrival and is forgotten with the visit -- it used to
        // be written to a saved target that the trade queue and Wonder Pick read, so following one
        // link repointed two pages the reader had not opened.
        await ReadyAsync();

        var set = Session.Index.OpenableSets.Skip(1).First();

        Services.GetService<Microsoft.AspNetCore.Components.NavigationManager>()!
                .NavigateTo($"packs?scope={set}");

        var page = RenderComponent<Packs>();

        Assert.Contains(Session.Sets.DisplayName(set), page.Find(".page-head").TextContent);
        Assert.Null(Session.State.Prefs.Target);

        // And it is this page's, not the app's: another Answer page opened now starts over.
        Assert.Equal("everything",
            RenderComponent<Trades>().FindComponent<PackProphet.Components.ScopePicker>().Instance.Scope);
    }

    [Fact]
    public async Task Each_Deluxe_pack_goes_on_sale_by_itself()
    {
        // B4b's Deluxe pack went on sale without A4b's, so the two cannot share a switch. With
        // B4b priced from A4b's rates, both are limited-time packs and each gets its own chip,
        // under the name the game uses.
        await ReadyAsync();
        Session.SetAssumedRates("B4b", "A4b");

        var page = await PageAsync();
        Assert.Equal(["Deluxe Pack: Mega", "Deluxe Pack: ex"],
            page.FindAll("#target-sheet .avail-chip .nm").Select(c => Flat(c.TextContent)));

        page.Find("#target-sheet .avail-chip").Click();

        page.WaitForAssertion(() =>
        {
            Assert.True(Session.IsLimitedPackAvailable("B4b:Deluxe Pack Mega"));
            Assert.False(Session.IsLimitedPackAvailable("A4b:Deluxe"));
        }, TimeSpan.FromSeconds(10));
    }
}
