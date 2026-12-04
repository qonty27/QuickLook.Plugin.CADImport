// Copyright © 2017-2026 QL-Win Contributors
//
// This file is part of QuickLook program.
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <http://www.gnu.org/licenses/>.

#if QUICKLOOK_MORE_MENU
using QuickLook.Common.Commands;
using QuickLook.Common.Plugin.MoreMenu;
using System.Collections.Generic;
using System.Windows.Forms;

namespace QuickLook.Plugin.CADImport;

public partial class Plugin : IMoreMenu
{
    public IEnumerable<IMenuItem> MenuItems
    {
        get
        {
            var buttons = new[] { MouseButtons.Left, MouseButtons.Middle, MouseButtons.Right };
            var items = new Dictionary<MouseButtons, MoreMenuItem>();
            var selected = PanButtonSettings.Get();

            foreach (var button in buttons)
            {
                items.Add(button, new MoreMenuItem
                {
                    Header = GetPanButtonHeader(button, selected),
                    Command = new RelayCommand(() =>
                    {
                        PanButtonSettings.Set(button);

                        foreach (var entry in items)
                            entry.Value.Header = GetPanButtonHeader(entry.Key, button);
                    }),
                });
            }

            // QuickLook 4.6.0 inserts top-level items only; use three exclusive choices.
            return new IMenuItem[] { items[MouseButtons.Left], items[MouseButtons.Middle], items[MouseButtons.Right] };
        }
    }

    private static string GetPanButtonHeader(MouseButtons button, MouseButtons selected)
    {
        return $"{(button == selected ? "✓ " : "")}Pan: {button} mouse button";
    }
}
#endif
