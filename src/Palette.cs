using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.AutoCAD.Windows;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace OFluid
{
    /// <summary>The docked OFluid palette.</summary>
    public static class Palette
    {
        static PaletteSet _ps;
        static PaletteView _view;

        public static void Show()
        {
            if (_ps == null)
            {
                _ps = new PaletteSet("OFluid", new Guid("6C3B0B52-6E57-4B0B-9C2B-3F0F0A9E5A12"))
                {
                    Style = PaletteSetStyles.ShowCloseButton | PaletteSetStyles.ShowAutoHideButton | PaletteSetStyles.ShowPropertiesMenu,
                    MinimumSize = new System.Drawing.Size(280, 560),
                };
                _view = new PaletteView();
                _ps.AddVisual("OFluid", _view);
            }
            _view.Refresh();
            bool first = !_ps.Visible && _ps.Dock == DockSides.None;
            _ps.Visible = true;
            if (first)
            {
                _ps.DockEnabled = DockSides.Left | DockSides.Right;
                _ps.Dock = DockSides.Right;
                _ps.Size = new System.Drawing.Size(300, 700);
            }
        }

        public static void ShowOnStartup()
        {
            void OnIdle(object s, EventArgs e)
            {
                if (AcApp.DocumentManager.MdiActiveDocument == null) return;
                AcApp.Idle -= OnIdle;
                try { Show(); } catch (Exception ex) { Log.Write("palette: " + ex); }
            }
            AcApp.Idle += OnIdle;
        }
    }

    /// <summary>Modern dark palette: tabs, icon tiles, tap-to-select chips, one-click Draw.</summary>
    public class PaletteView : UserControl
    {
        // ---- theme
        static SolidColorBrush B(uint argb) { var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb)); b.Freeze(); return b; }
        static readonly Brush Bg = B(0xFF252A33), Card = B(0xFF2F3541), CardHover = B(0xFF3A4150), Line = B(0xFF3F4757),
            Text = B(0xFFE7EAF0), Sub = B(0xFF97A1B3), Accent = B(0xFF2F8CF0), AccentHover = B(0xFF4A9CF5), AccentSoft = B(0x332F8CF0);

        readonly StackPanel _content = new() { Margin = new Thickness(12, 4, 12, 16) };
        readonly UniformGrid _tabs = new() { Columns = 4, Margin = new Thickness(10, 8, 10, 6) };
        readonly ContentControl _drawBar = new() { Margin = new Thickness(12, 10, 12, 0) };
        string _tab = "Draw";

        public PaletteView()
        {
            Background = Bg;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 12;
            Foreground = Text;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            var root = new DockPanel();
            var header = new StackPanel();
            var title = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 12, 12, 0) };
            title.Children.Add(Icons.Shape("Plumbing", Accent, 18, 2));
            title.Children.Add(new TextBlock { Text = "OFluid", FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            title.Children.Add(new TextBlock { Text = "MEP 2D", Foreground = Sub, FontSize = 11, Margin = new Thickness(7, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            header.Children.Add(title);
            header.Children.Add(_drawBar);      // Draw is always at the top, on every tab
            header.Children.Add(_tabs);
            header.Children.Add(new Border { Height = 1, Background = Line, Margin = new Thickness(12, 0, 12, 0) });
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);
            root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _content });
            Content = root;
        }

        // ---- building blocks
        static void Run(string cmd) =>
            AcApp.DocumentManager.MdiActiveDocument?.SendStringToExecute("\x03\x03" + cmd + " ", true, false, false);

        static TextBlock Section(string t) => new()
        {
            Text = t.ToUpperInvariant(), Foreground = Sub, FontSize = 10.5, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, 14, 0, 6),
        };

        static Border Clickable(UIElement child, Action click, bool selected = false, Brush normal = null, Brush hover = null, double radius = 6, Thickness? pad = null)
        {
            normal ??= selected ? AccentSoft : Card;
            hover ??= selected ? AccentSoft : CardHover;
            var b = new Border
            {
                Child = child, Background = normal, CornerRadius = new CornerRadius(radius), Padding = pad ?? new Thickness(10, 6, 10, 6),
                BorderThickness = new Thickness(1), BorderBrush = selected ? Accent : Brushes.Transparent, Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 6, 6),
            };
            b.MouseEnter += (s, e) => b.Background = hover;
            b.MouseLeave += (s, e) => b.Background = normal;
            b.MouseLeftButtonUp += (s, e) => click();
            return b;
        }

        static Border Chip(string text, bool selected, Action click, Brush dot = null, string tip = null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            if (dot != null) sp.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = dot, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = text, Foreground = selected ? Text : Sub, FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal });
            var b = Clickable(sp, click, selected, pad: new Thickness(10, 5, 10, 5), radius: 12);
            if (tip != null) b.ToolTip = tip;
            return b;
        }

        static TextBlock Label(string text, Brush fg, double size = 12, bool bold = false) => new()
        {
            Text = text, Foreground = fg, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        };

        /// <summary>Icon + label on one line (never wraps; long labels end with ...).</summary>
        static Border Tile(string icon, string label, Action click, bool selected = false, string tip = null)
        {
            var dp = new DockPanel { LastChildFill = true };
            var ic = Icons.Shape(icon, selected ? Accent : Text, 18);
            DockPanel.SetDock(ic, Dock.Left);
            dp.Children.Add(ic);
            var tb = Label(label, selected ? Text : Sub, 12, selected);
            tb.Margin = new Thickness(8, 0, 0, 0);
            dp.Children.Add(tb);
            var b = Clickable(dp, click, selected, pad: new Thickness(9, 7, 6, 7), radius: 7);
            b.ToolTip = tip ?? label;
            return b;
        }

        static UniformGrid Grid(int cols, params UIElement[] items)
        {
            var g = new UniformGrid { Columns = cols };
            foreach (var i in items) g.Children.Add(i);
            return g;
        }

        static WrapPanel Wrap(params UIElement[] items)
        {
            var w = new WrapPanel();
            foreach (var i in items) w.Children.Add(i);
            return w;
        }

        static Border Primary(string icon, string text, Action click)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(Icons.Shape(icon, Brushes.White, 20, 2));
            var t = Label(text, Brushes.White, 13.5, true); t.Margin = new Thickness(8, 0, 0, 0);
            sp.Children.Add(t);
            var b = Clickable(sp, click, normal: Accent, hover: AccentHover, radius: 8, pad: new Thickness(10, 9, 10, 9));
            b.Margin = new Thickness(0, 0, 0, 0);
            return b;
        }

        static Border Toggle(string label, bool on, Action<bool> set)
        {
            var knob = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = Brushes.White, HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(3) };
            var track = new Border { Width = 36, Height = 20, CornerRadius = new CornerRadius(10), Background = on ? Accent : Line, Child = knob };
            var dp = new DockPanel();
            DockPanel.SetDock(track, Dock.Right);
            dp.Children.Add(track);
            dp.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var b = Clickable(dp, () => set(!on), pad: new Thickness(12, 9, 10, 9));
            b.Margin = new Thickness(0, 0, 0, 6);
            return b;
        }

        static TextBox Input(string text, Action<string> commit, string tip)
        {
            var t = new TextBox
            {
                Text = text, Background = Card, Foreground = Text, CaretBrush = Text, BorderBrush = Line, BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 8, 6), FontSize = 13, ToolTip = tip, Margin = new Thickness(0, 0, 0, 6),
            };
            t.KeyDown += (s, e) => { if (e.Key == Key.Enter) commit(t.Text); };
            t.LostFocus += (s, e) => commit(t.Text);
            return t;
        }

        static readonly System.Collections.Generic.Dictionary<short, uint> Aci = new()
        {
            [1] = 0xFF0000, [2] = 0xFFFF00, [3] = 0x00FF00, [4] = 0x00FFFF, [5] = 0x0000FF, [6] = 0xFF00FF, [7] = 0xFFFFFF,
            [8] = 0x808080, [9] = 0xC0C0C0, [10] = 0xFF0000, [30] = 0xFF7F00, [34] = 0xCC6600, [82] = 0x7FFF00,
            [140] = 0x00BFFF, [150] = 0x007FFF,
        };

        static Brush AciBrush(short aci) => Aci.TryGetValue(aci, out var c) ? B(0xFF000000 | c) : Sub;

        // ---- pages
        public void Refresh()
        {
            var s = Settings.Current;
            var fam0 = Catalog.Get(s.FamilyId);
            var bar = new StackPanel();
            bar.Children.Add(Primary("draw", $"Draw   {s.System}  ·  {Catalog.Resolve(fam0, s.SizeKey)?.Label ?? s.SizeKey}", () => Run("OFDRAW")));
            bar.Children.Add(new TextBlock
            {
                Text = $"{Systems.Get(s.System).Name}  ·  {fam0?.ShortName ?? s.FamilyId}",
                Foreground = Sub, FontSize = 11, Margin = new Thickness(2, 5, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
            });
            _drawBar.Content = bar;

            _tabs.Children.Clear();
            foreach (var (name, icon) in new[] { ("Draw", "draw"), ("Valves", "valve"), ("Modify", "size"), ("Options", "settings") })
            {
                bool sel = _tab == name;
                var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                var ic = Icons.Shape(icon, sel ? Accent : Sub, 16); ic.HorizontalAlignment = HorizontalAlignment.Center;
                sp.Children.Add(ic);
                var tb = Label(name, sel ? Text : Sub, 11, sel); tb.HorizontalAlignment = HorizontalAlignment.Center; tb.Margin = new Thickness(0, 3, 0, 0);
                sp.Children.Add(tb);
                var t = Clickable(sp, () => { _tab = name; Refresh(); }, sel, pad: new Thickness(2, 6, 2, 5), radius: 7);
                t.Margin = new Thickness(2, 0, 2, 0);
                _tabs.Children.Add(t);
            }
            _content.Children.Clear();
            try
            {
                if (_tab == "Draw") DrawPage();
                else if (_tab == "Valves") ValvesPage();
                else if (_tab == "Modify") ModifyPage();
                else OptionsPage();
            }
            catch (Exception ex) { Log.Write("palette refresh: " + ex); }
        }

        void Change(Action a) { a(); Refresh(); }

        void DrawPage()
        {
            var s = Settings.Current;
            _content.Children.Add(Section("Discipline"));
            _content.Children.Add(Grid(2, Systems.Disciplines.Select(d =>
                (UIElement)Tile(d, d, () => Change(() => Commands.ApplyDiscipline(d)), d == s.Discipline)).ToArray()));

            _content.Children.Add(Section("System"));
            _content.Children.Add(Wrap(Systems.All.Where(x => x.Discipline == s.Discipline).Select(x =>
                (UIElement)Chip(x.Code, x.Code == s.System, () => Change(() => Commands.ApplySystem(x.Code)), AciBrush(x.Color), x.Name)).ToArray()));

            _content.Children.Add(Section("Material"));
            _content.Children.Add(Wrap(Catalog.ForDiscipline(s.Discipline).Select(f =>
                (UIElement)Chip(f.ShortName, f.Id == s.FamilyId, () => Change(() => Commands.ApplyFamily(f.Id)))).ToArray()));

            var fam = Catalog.Get(s.FamilyId);
            _content.Children.Add(Section(fam != null && fam.IsRect ? "Size  (W x H, mm)" : "Size  (mm)"));
            if (fam != null)
            {
                _content.Children.Add(Input(s.SizeKey, v =>
                {
                    var d = Catalog.Resolve(fam, v);
                    if (d != null && d.Key != Settings.Current.SizeKey) Change(() => { Settings.Current.SizeKey = d.Key; Settings.Save(); });
                }, fam.IsRect ? "Type any size, e.g. 600x400, then Enter" : "Type any size (also sizes not in the list), then Enter"));
                _content.Children.Add(Wrap(fam.Sizes.Select(z =>
                    (UIElement)Chip(z.Label, z.Key == s.SizeKey, () => Change(() => { Settings.Current.SizeKey = z.Key; Settings.Save(); }),
                        tip: fam.IsDuct ? null : $"OD {z.Od:0.#} mm{(string.IsNullOrEmpty(z.Joint) ? "" : " - " + z.Joint)}")).ToArray()));
                var dims = Catalog.Resolve(fam, s.SizeKey);
                if (dims != null)
                    _content.Children.Add(new TextBlock
                    {
                        Text = fam.IsDuct ? $"{dims.Label}  ·  elbow R {dims.E90:0} mm" : $"OD {dims.W:0.#} mm  ·  elbow 90° {dims.E90:0.#} mm{(dims.Joint != "" ? "  ·  " + dims.Joint : "")}{(dims.Custom ? "  ·  custom" : "")}",
                        Foreground = Sub, FontSize = 11, Margin = new Thickness(2, 2, 0, 0), TextWrapping = TextWrapping.Wrap,
                    });
            }

            _content.Children.Add(Section("Rise / drop"));
            _content.Children.Add(Grid(2,
                Tile("elbowUp", "Elbow up", () => Run("OFELBOWUP"), tip: "Elbow up at the end of a run"),
                Tile("elbowDown", "Elbow down", () => Run("OFELBOWDOWN"), tip: "Elbow down at the end of a run"),
                Tile("teeUp", "Tee up", () => Run("OFTEEUP"), tip: "Tee on a run, branch going up"),
                Tile("teeDown", "Tee down", () => Run("OFTEEDOWN"), tip: "Tee on a run, branch going down"),
                Tile("riserTee", "Riser tee", () => Run("OFRISERTEE"), tip: "Vertical tee: riser goes up and down, the pipe is the branch"),
                Tile("remove", "Remove", () => Run("OFVREMOVE"), tip: "Remove the nearest rise/drop or valve")));
            _content.Children.Add(new TextBlock
            {
                Text = "While drawing: R = elbow up (rise), D = elbow down (drop) and keep drawing on the other level, T = riser tee, U or Ctrl+Z = undo last point. Start on a pipe end, riser or tee up/down to continue from it.",
                Foreground = Sub, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6, 0, 0),
            });
        }

        void ValvesPage()
        {
            var s = Settings.Current;
            var fam = Catalog.Get(s.FamilyId);
            var list = fam == null ? new System.Collections.Generic.List<ValveType>() : ValveCatalog.For(fam.Id).ToList();
            _content.Children.Add(Section(fam == null ? "Valves" : $"Valves for {fam.ShortName}"));
            if (list.Count == 0)
            {
                _content.Children.Add(new TextBlock { Text = "No valves for this material.", Foreground = Sub, Margin = new Thickness(2, 0, 0, 0) });
                return;
            }
            foreach (var v in list)
            {
                var b = Tile("valve", v.Name, () => Run("OFVALVE " + v.Id), tip: $"{v.Name} - pick points on pipes/ducts");
                b.Margin = new Thickness(0, 0, 0, 5);
                _content.Children.Add(b);
            }
            _content.Children.Add(new TextBlock
            {
                Text = "Click a valve, then pick points on pipes. Valves of other materials appear when you choose that material. Erase a valve to remove it (the pipe stays).",
                Foreground = Sub, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 8, 0, 0),
            });
        }

        void ModifyPage()
        {
            _content.Children.Add(Section("Selected pipes / ducts"));
            _content.Children.Add(Grid(2,
                Tile("size", "Size", () => Run("OFSIZE"), tip: "Change size of selected runs"),
                Tile("system", "System", () => Run("OFSYSTEM"), tip: "Change system of selected runs"),
                Tile("tag", "Tag", () => Run("OFTAG"), tip: "Tag on / off / suffix"),
                Tile("split", "Split", () => Run("OFSPLIT"), tip: "Split a run in two at a point"),
                Tile("info", "Info", () => Run("OFINFO"), tip: "Show run data"),
                Tile("remove", "Remove event", () => Run("OFVREMOVE"), tip: "Remove the nearest rise/drop or valve")));
            _content.Children.Add(Section("Drawing"));
            _content.Children.Add(Grid(2,
                Tile("rebuild", "Rebuild all", () => Run("OFREGEN"), tip: "Rebuild every pipe, fitting and tag"),
                Tile("catalog", "Reload", () => Run("OFCATALOG"), tip: "Reload catalogues and valves")));
            _content.Children.Add(new TextBlock
            {
                Text = "MOVE, COPY, STRETCH, ROTATE and MIRROR work on pipes and ducts - fittings follow. Erasing a fitting removes only that fitting; Rebuild all brings plain elbows/tees back.",
                Foreground = Sub, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 10, 0, 0),
            });
        }

        void OptionsPage()
        {
            var s = Settings.Current;
            _content.Children.Add(Section("Tags"));
            _content.Children.Add(Toggle("Tag new pipes / ducts", s.AutoTag, v => Change(() => { s.AutoTag = v; Settings.Save(); })));
            _content.Children.Add(new TextBlock { Text = "Tag suffix (e.g. @+3.20)", Foreground = Sub, Margin = new Thickness(2, 6, 0, 4) });
            _content.Children.Add(Input(s.TagSuffix, v => { s.TagSuffix = v.Trim(); Settings.Save(); }, "Added after size and system"));
            _content.Children.Add(new TextBlock { Text = "Tag text height (mm)", Foreground = Sub, Margin = new Thickness(2, 6, 0, 4) });
            _content.Children.Add(Input(s.TagHeight.ToString("0.##"), v =>
            {
                if (double.TryParse(v, out double h) && h > 0) { s.TagHeight = h; Settings.Save(); }
            }, "Applies to new / rebuilt tags"));
            _content.Children.Add(Section("Display"));
            _content.Children.Add(Toggle("Show centrelines", s.ShowCenterline, v => Change(() =>
            {
                s.ShowCenterline = v; Settings.Save();
                var doc = AcApp.DocumentManager.MdiActiveDocument;
                if (doc != null) Commands.ApplyCenterlineVisibility(doc);
            })));
        }
    }
}
