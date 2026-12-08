using Proof.Domain;

namespace Proof.Tests;

public class PaletteTests
{
    [Test]
    public void Layout_commands_name_the_action_the_current_state_allows()
    {
        var open = Palette.ShellCommands(queueOpen: true, inspectorOpen: false, dark: true);
        open.Single(c => c.Id == Palette.ToggleQueue).Label.Should().Be("Hide queue panel");
        open.Single(c => c.Id == Palette.ToggleInspector).Label.Should().Be("Show inspector panel");
        open.Single(c => c.Id == Palette.ToggleTheme).Label.Should().Be("Switch to light theme");
    }

    [Test]
    public void Blank_query_keeps_every_command_in_order()
    {
        var all = Palette.ShellCommands(true, true, true);
        Palette.Filter(all, "  ").Should().Equal(all);
    }

    [Test]
    public void Query_matches_label_or_group_ignoring_case()
    {
        var all = Palette.ShellCommands(true, true, true);
        Palette.Filter(all, "RECORDS").Select(c => c.Id).Should().Equal(Palette.GoRecords);
        Palette.Filter(all, "layout").Select(c => c.Id).Should().Equal(Palette.ToggleQueue, Palette.ToggleInspector);
    }

    [Test]
    public void Query_with_no_match_is_empty()
    {
        Palette.Filter(Palette.ShellCommands(true, true, true), "bolt").Should().BeEmpty();
    }

    [Test]
    public void Workbench_commands_add_points_and_views_once_a_part_is_inspecting()
    {
        var none = Palette.Commands(WorkbenchRules.Fresh(), true, true, true, false);
        none.Should().NotContain(c => c.Group == "Points");
        none.Select(c => c.Group).Distinct().Should().Equal("Queue", "Go to", "Layout", "View", "Help");

        var s = WorkbenchRules.Advance(WorkbenchRules.CompleteScan(WorkbenchRules.BeginScan(WorkbenchRules.OpenPart(WorkbenchRules.Fresh(), 0)), 0, DateTimeOffset.Now), 2);
        var cmds = Palette.Commands(s, true, true, true, false);
        cmds.Count(c => c.Group == "Points").Should().Be(8);
        cmds.Should().Contain(c => c.Id == Palette.Capture);
        cmds.Should().NotContain(c => c.Label == "Stress test view");
        Palette.Filter(cmds, "bolt c").Single().Id.Should().Be(Palette.PointPrefix + 2);
    }
}
