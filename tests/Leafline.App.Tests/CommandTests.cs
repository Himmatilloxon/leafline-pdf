using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Xunit;

namespace Leafline.App.Tests
{
    public class CommandTests
    {
        [Fact]
        public void Every_module_command_is_reachable_and_has_a_known_icon() => Window.Run("simple_text.pdf", w =>
        {
            var all = Features.Modules.SelectMany(m => m.GetCommands()).ToArray(); Assert.NotEmpty(all);
            var tops = w.Form.MainMenuStrip.Items.Cast<ToolStripItem>().Where(i => i.Available).Select(i => i.Name.Substring(5)).ToArray();
            Assert.Contains("Sign", tops);
            var problems = all.Where(c => c.Menu != null && !tops.Contains(c.Menu.Split('/')[0])).Select(c => "menu " + c.Id)
                .Concat(all.Where(c => c.Icon != null && !Icons.Exists(c.Icon)).Select(c => "icon " + c.Icon))
                .Concat(all.GroupBy(c => c.Id).Where(g => g.Count() > 1).Select(g => "duplicate " + g.Key))
                .Concat(all.Where(c => c.Shortcut != Keys.None && w.Form.ShortcutOwner(c.Shortcut) != c.Id).Select(c => "shortcut " + c.Id + " taken by " + w.Form.ShortcutOwner(c.Shortcut)))
                .Concat(all.Where(c => c.Menu == null && c.ToolbarGroup == null).Select(c => "unreachable " + c.Id));
            var list = string.Join("; ", problems.Distinct()); Assert.True(list == "", list);
        });
    }
}
