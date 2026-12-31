using System;
using System.Globalization;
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
    /// <summary>The docked OFluid palette styled with the Ozil brand (BRAND.md v12).</summary>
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
                    MinimumSize = new System.Drawing.Size(296, 580),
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
                _ps.Size = new System.Drawing.Size(320, 740);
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

    /// <summary>
    /// OFluid dark palette: true black ground (#0A0A0A), solid carbon controls (#151515) with thin
    /// Cream rim (35%), one Wine Red (#801A22) primary action, solid Cream selected chips.
    /// </summary>
    public class PaletteView : UserControl
    {
        readonly StackPanel _content = new() { Margin = new Thickness(12, 4, 12, 18) };
        readonly UniformGrid _tabs = new() { Columns = 4, Margin = new Thickness(12, 10, 12, 8) };
        readonly ContentControl _drawBar = new() { Margin = new Thickness(12, 12, 12, 0) };
        string _tab = "Draw";
        string _valveFilter = "";
        string _docUnitMode = "Auto";
        double _docPlotScale = 100;
        bool _suppress;
        bool _subscribed;

        public PaletteView()
        {
            Background = OzilTheme.Bg;
            FontFamily = OzilTheme.BodyFont;
            FontSize = 12.5;
            Foreground = OzilTheme.Text;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            var root = new DockPanel();
            var header = new StackPanel { Background = OzilTheme.Bg };

            // Brand header: OFluid geometric mark + OFluid title + calm tagline
            var brand = new DockPanel { Margin = new Thickness(14, 14, 14, 0) };
            var mark = Icons.OFluidMark(28);
            mark.Margin = new Thickness(0, 0, 10, 0);
            mark.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(mark, Dock.Left);
            brand.Children.Add(mark);

            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(new TextBlock
            {
                Text = "OFluid",
                FontFamily = OzilTheme.HeadingFont,
                FontSize = 19,
                FontWeight = FontWeights.Light,
                Foreground = OzilTheme.Text,
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = "Built to be invisible.",
                FontSize = 10.5,
                Foreground = OzilTheme.Muted,
                Margin = new Thickness(0, 1, 0, 0),
            });
            brand.Children.Add(titleStack);

            header.Children.Add(brand);
            header.Children.Add(_drawBar);
            header.Children.Add(_tabs);
            header.Children.Add(new Border { Height = 1, Background = OzilTheme.Line, Margin = new Thickness(12, 0, 12, 0) });

            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _content };
            scroll.Resources.Add(typeof(ScrollBar), BuildDarkScrollBarStyle());
            root.Children.Add(scroll);
            Content = root;

            Loaded += (s, e) => Subscribe();
            Unloaded += (s, e) => Unsubscribe();
            Subscribe();
            SyncDocConfig(AcApp.DocumentManager.MdiActiveDocument);
        }

        void Subscribe()
        {
            if (_subscribed) return;
            _subscribed = true;
            Settings.Changed += OnSettingsChanged;
            AcApp.DocumentManager.DocumentActivated += OnDocActivated;
        }

        void Unsubscribe()
        {
            if (!_subscribed) return;
            _subscribed = false;
            Settings.Changed -= OnSettingsChanged;
            AcApp.DocumentManager.DocumentActivated -= OnDocActivated;
        }

        void SyncDocConfig(Autodesk.AutoCAD.ApplicationServices.Document doc)
        {
            string mode = "Auto";
            double ps = Settings.Current.PlotScale > 0 ? Settings.Current.PlotScale : 100;
            if (doc != null)
            {
                try
                {
                    using var tr = doc.Database.TransactionManager.StartOpenCloseTransaction();
                    if (DrawingConfig.TryRead(doc.Database, tr, out string uMode, out double dPs))
                    {
                        if (!string.IsNullOrWhiteSpace(uMode)) mode = uMode;
                        if (dPs > 0) ps = dPs;
                    }
                    tr.Commit();
                }
                catch { }
            }
            _docUnitMode = mode;
            _docPlotScale = ps;
        }

        void OnDocActivated(object sender, Autodesk.AutoCAD.ApplicationServices.DocumentCollectionEventArgs e)
        {
            if (_suppress || e?.Document == null) return;
            SyncDocConfig(e.Document);
            OnSettingsChanged();
        }

        static void SaveDrawingUnitsIfOpen(string unitMode, double plotScale, bool regen = false)
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                using (doc.LockDocument())
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    DrawingConfig.Save(doc.Database, tr, unitMode, plotScale);
                    tr.Commit();
                }
                if (regen) Engine.RegenAll(doc);
            }
            catch { }
        }

        static Style BuildDarkScrollBarStyle()
        {
            const string xaml = @"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
                 TargetType='ScrollBar'>
  <Grid Background='#0A0A0A' Width='7'>
    <Track x:Name='PART_Track' IsDirectionReversed='True' Focusable='False'>
      <Track.DecreaseRepeatButton>
        <RepeatButton Command='{x:Static ScrollBar.PageUpCommand}' Focusable='False' Opacity='0'/>
      </Track.DecreaseRepeatButton>
      <Track.IncreaseRepeatButton>
        <RepeatButton Command='{x:Static ScrollBar.PageDownCommand}' Focusable='False' Opacity='0'/>
      </Track.IncreaseRepeatButton>
      <Track.Thumb>
        <Thumb>
          <Thumb.Template>
            <ControlTemplate TargetType='Thumb'>
              <Border x:Name='bar' Background='#2B2B2B' CornerRadius='3' Margin='1,2,1,2'/>
              <ControlTemplate.Triggers>
                <Trigger Property='IsMouseOver' Value='True'>
                  <Setter TargetName='bar' Property='Background' Value='#6B655E'/>
                </Trigger>
                <Trigger Property='IsDragging' Value='True'>
                  <Setter TargetName='bar' Property='Background' Value='#A39C93'/>
                </Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </Thumb.Template>
        </Thumb>
      </Track.Thumb>
    </Track>
  </Grid>
</ControlTemplate>";
            var style = new Style(typeof(ScrollBar));
            style.Setters.Add(new Setter(Control.TemplateProperty, (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml)));
            style.Setters.Add(new Setter(FrameworkElement.WidthProperty, 7.0));
            style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 7.0));
            style.Setters.Add(new Setter(Control.BackgroundProperty, OzilTheme.Bg));
            return style;
        }

        void OnSettingsChanged()
        {
            if (_suppress) return;
            try
            {
                if (Dispatcher.CheckAccess()) Refresh();
                else Dispatcher.BeginInvoke(new Action(Refresh));
            }
            catch { }
        }

        static void Run(string cmd) =>
            AcApp.DocumentManager.MdiActiveDocument?.SendStringToExecute("\x03\x03" + cmd + " ", true, false, false);

        static TextBlock Section(string t) => new()
        {
            Text = t.ToUpperInvariant(),
            Foreground = OzilTheme.Muted,
            FontSize = 10,
            FontWeight = FontWeights.Medium,
            Margin = new Thickness(2, 16, 0, 6),
        };

        static Border Clickable(UIElement child, Action click, bool selected = false,
            Brush normal = null, Brush hover = null, Brush border = null, double radius = 8, Thickness? pad = null)
        {
            normal ??= selected ? OzilTheme.Text : OzilTheme.Surface;
            hover ??= selected ? OzilTheme.Text : OzilTheme.SurfaceHover;
            border ??= selected ? OzilTheme.Text : OzilTheme.Rim;
            var b = new Border
            {
                Child = child,
                Background = normal,
                CornerRadius = new CornerRadius(radius),
                Padding = pad ?? new Thickness(10, 6, 10, 6),
                BorderThickness = new Thickness(1),
                BorderBrush = border,
                Cursor = Cursors.Hand,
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
            if (dot != null)
                sp.Children.Add(new Border
                {
                    Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5),
                    Background = dot, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                });
            sp.Children.Add(new TextBlock
            {
                Text = text,
                Foreground = selected ? OzilTheme.TextOnCream : OzilTheme.TextSoft,
                FontWeight = selected ? FontWeights.Medium : FontWeights.Normal,
                FontSize = 11.5,
            });
            var b = Clickable(sp, click, selected, pad: new Thickness(10, 5, 10, 5), radius: 14);
            if (tip != null) b.ToolTip = tip;
            return b;
        }

        static TextBlock Label(string text, Brush fg, double size = 12, bool bold = false) => new()
        {
            Text = text, Foreground = fg, FontSize = size, FontWeight = bold ? FontWeights.Medium : FontWeights.Normal,
            TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        };

        static Border Tile(string icon, string label, Action click, bool selected = false, string tip = null)
        {
            var dp = new DockPanel { LastChildFill = true };
            var ic = Icons.Shape(icon, selected ? OzilTheme.TextOnCream : OzilTheme.Text, 16, 1.5);
            DockPanel.SetDock(ic, Dock.Left);
            dp.Children.Add(ic);
            var tb = Label(label, selected ? OzilTheme.TextOnCream : OzilTheme.TextSoft, 11.5, selected);
            tb.Margin = new Thickness(8, 0, 0, 0);
            dp.Children.Add(tb);
            var b = Clickable(dp, click, selected, pad: new Thickness(10, 8, 8, 8), radius: 8);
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

        static Border Toggle(string label, bool on, Action<bool> set)
        {
            var knob = new Border
            {
                Width = 14, Height = 14, CornerRadius = new CornerRadius(7),
                Background = on ? OzilTheme.TextOnCream : OzilTheme.Muted,
                HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Margin = new Thickness(3),
            };
            var track = new Border
            {
                Width = 36, Height = 20, CornerRadius = new CornerRadius(10),
                Background = on ? OzilTheme.Text : OzilTheme.Bg,
                BorderBrush = OzilTheme.Rim, BorderThickness = new Thickness(1),
                Child = knob,
            };
            var dp = new DockPanel();
            DockPanel.SetDock(track, Dock.Right);
            dp.Children.Add(track);
            dp.Children.Add(new TextBlock { Text = label, Foreground = OzilTheme.TextSoft, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            var b = Clickable(dp, () => set(!on), selected: false, pad: new Thickness(12, 8, 10, 8), radius: 8);
            b.Margin = new Thickness(0, 0, 0, 6);
            return b;
        }

        static TextBox Input(string text, Action<string> commit, string tip)
        {
            var t = new TextBox
            {
                Text = text, Background = OzilTheme.Surface, Foreground = OzilTheme.Text, CaretBrush = OzilTheme.Text,
                BorderBrush = OzilTheme.Rim, BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 6, 9, 6), FontSize = 12.5, ToolTip = tip, Margin = new Thickness(0, 0, 0, 6),
            };
            t.KeyDown += (s, e) => { if (e.Key == Key.Enter) commit(t.Text); };
            t.LostFocus += (s, e) => commit(t.Text);
            return t;
        }

        void Change(Action a)
        {
            _suppress = true;
            try { a(); }
            finally { _suppress = false; }
            Refresh();
        }

        // ---- pages
        public void Refresh()
        {
            var s = Settings.Current;
            var fam0 = Catalog.Get(s.FamilyId);
            var sizeLbl = Catalog.Resolve(fam0, s.SizeKey)?.Label ?? s.SizeKey;

            // Single Wine Red highlight per screen (BRAND.md): Draw primary button + quiet carbon Match button
            var bar = new StackPanel();
            var ctaRow = new Grid();
            ctaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ctaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            ctaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var drawSp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            drawSp.Children.Add(Icons.Shape("draw", OzilTheme.Text, 18, 1.8));
            var drawLbl = Label($"Draw  {s.System} · {sizeLbl}", OzilTheme.Text, 13, true);
            drawLbl.Margin = new Thickness(8, 0, 0, 0);
            drawSp.Children.Add(drawLbl);
            var drawBtn = Clickable(drawSp, () => Run("OFDRAW"),
                normal: OzilTheme.WineRed, hover: OzilTheme.WineRedHover, border: OzilTheme.Rim, radius: 18, pad: new Thickness(12, 10, 12, 10));
            drawBtn.Margin = new Thickness(0);
            System.Windows.Controls.Grid.SetColumn(drawBtn, 0);
            ctaRow.Children.Add(drawBtn);

            var matchBtn = Clickable(Icons.Shape("match", OzilTheme.Text, 16, 1.6), () => Run("OFMATCH"),
                normal: OzilTheme.Surface, hover: OzilTheme.SurfaceHover, border: OzilTheme.Rim, radius: 18, pad: new Thickness(12, 10, 12, 10));
            matchBtn.Margin = new Thickness(0);
            matchBtn.ToolTip = "Match properties from an existing run (OFMATCH)";
            System.Windows.Controls.Grid.SetColumn(matchBtn, 2);
            ctaRow.Children.Add(matchBtn);

            bar.Children.Add(ctaRow);
            bar.Children.Add(new TextBlock
            {
                Text = $"{Systems.Get(s.System).Name}  ·  {fam0?.ShortName ?? s.FamilyId}  ·  1:{_docPlotScale:0}",
                Foreground = OzilTheme.Muted, FontSize = 10.5, Margin = new Thickness(2, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
            });
            _drawBar.Content = bar;

            _tabs.Children.Clear();
            foreach (var (name, icon) in new[] { ("Draw", "draw"), ("Tools", "offset"), ("Valves", "valve"), ("Options", "settings") })
            {
                bool sel = _tab == name;
                var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                var ic = Icons.Shape(icon, sel ? OzilTheme.TextOnCream : OzilTheme.Muted, 14, 1.5);
                ic.HorizontalAlignment = HorizontalAlignment.Center;
                sp.Children.Add(ic);
                var tb = Label(name, sel ? OzilTheme.TextOnCream : OzilTheme.Muted, 10.5, sel);
                tb.HorizontalAlignment = HorizontalAlignment.Center;
                tb.Margin = new Thickness(0, 3, 0, 0);
                sp.Children.Add(tb);
                var t = Clickable(sp, () => { _tab = name; Refresh(); }, sel, pad: new Thickness(2, 6, 2, 5), radius: 10);
                t.Margin = new Thickness(2, 0, 2, 0);
                _tabs.Children.Add(t);
            }

            _content.Children.Clear();
            try
            {
                if (_tab == "Draw") DrawPage();
                else if (_tab == "Tools") ToolsPage();
                else if (_tab == "Valves") ValvesPage();
                else OptionsPage();
            }
            catch (Exception ex) { Log.Write("palette refresh: " + ex); }
        }

        void DrawPage()
        {
            var s = Settings.Current;
            _content.Children.Add(Section("Discipline"));
            _content.Children.Add(Grid(2, Systems.Disciplines.Select(d =>
                (UIElement)Tile(d, d, () => Change(() => Commands.ApplyDiscipline(d)), d == s.Discipline)).ToArray()));

            _content.Children.Add(Section("System"));
            _content.Children.Add(Wrap(Systems.All.Where(x => x.Discipline == s.Discipline).Select(x =>
                (UIElement)Chip(x.Code, x.Code == s.System, () => Change(() => Commands.ApplySystem(x.Code)),
                    OzilTheme.TechnicalBrush(x.GetRgb(s.ColorTone)), x.Name)).ToArray()));

            _content.Children.Add(Section("Material"));
            _content.Children.Add(Wrap(Catalog.ForDiscipline(s.Discipline).Select(f =>
                (UIElement)Chip(f.ShortName, f.Id == s.FamilyId, () => Change(() => Commands.ApplyFamily(f.Id)))).ToArray()));

            var fam = Catalog.Get(s.FamilyId);
            _content.Children.Add(Section(fam != null && fam.IsRect ? "Size (W x H mm)" : "Size (mm)"));
            if (fam != null)
            {
                _content.Children.Add(Input(s.SizeKey, v =>
                {
                    var d = Catalog.Resolve(fam, v);
                    if (d != null && d.Key != Settings.Current.SizeKey)
                        Change(() => { Settings.Current.SizeKey = d.Key; Settings.Save(); });
                }, fam.IsRect ? "Type any size, e.g. 600x400, then Enter" : "Type any size in mm, then Enter"));

                _content.Children.Add(Wrap(fam.Sizes.Select(z =>
                    (UIElement)Chip(z.Label, z.Key == s.SizeKey, () => Change(() => { Settings.Current.SizeKey = z.Key; Settings.Save(); }),
                        tip: fam.IsDuct ? null : $"OD {z.Od:0.#} mm{(string.IsNullOrEmpty(z.Joint) ? "" : " - " + z.Joint)}")).ToArray()));

                var dims = Catalog.Resolve(fam, s.SizeKey);
                if (dims != null)
                {
                    string info;
                    if (fam.IsDuct)
                    {
                        var (ga, thk, kgM2) = DuctGaugeCatalog.Lookup(dims);
                        info = $"{dims.Label}  ·  {ga} ga ({thk:0.00} mm, {kgM2:0.00} kg/m²)  ·  elbow R {dims.R:0} mm";
                    }
                    else
                    {
                        info = $"OD {dims.W:0.#} mm  ·  elbow 90 deg {dims.E90:0.#} mm{(dims.Joint != "" ? "  ·  " + dims.Joint : "")}{(dims.Custom ? "  ·  custom" : "")}";
                    }
                    _content.Children.Add(new TextBlock
                    {
                        Text = info,
                        Foreground = OzilTheme.Muted, FontSize = 11, Margin = new Thickness(2, 2, 0, 0), TextWrapping = TextWrapping.Wrap,
                    });
                }
            }

            _content.Children.Add(Section("Justification"));
            _content.Children.Add(Grid(3,
                Chip("Center", s.Justification == "C", () => Change(() => { s.Justification = "C"; Settings.Save(); })),
                Chip("Left", s.Justification == "L", () => Change(() => { s.Justification = "L"; Settings.Save(); })),
                Chip("Right", s.Justification == "R", () => Change(() => { s.Justification = "R"; Settings.Save(); }))));

            _content.Children.Add(Section("Rise / Drop / Cap"));
            _content.Children.Add(Grid(2,
                Tile("elbowUp", "Elbow up", () => Run("OFELBOWUP"), tip: "Elbow up at run end"),
                Tile("elbowDown", "Elbow down", () => Run("OFELBOWDOWN"), tip: "Elbow down at run end"),
                Tile("teeUp", "Tee up", () => Run("OFTEEUP"), tip: "Tee on run, branch going up"),
                Tile("teeDown", "Tee down", () => Run("OFTEEDOWN"), tip: "Tee on run, branch going down"),
                Tile("riserTee", "Riser tee", () => Run("OFRISERTEE"), tip: "Vertical riser tee (up and down)"),
                Tile("cap", "End cap", () => Run("OFCAP"), tip: "Toggle end cap or blind flange")));

            _content.Children.Add(new TextBlock
            {
                Text = "During OFDRAW: S size, J justify, O wall offset, E elevation, R rise, D drop, T riser tee, C cap, U undo last point.",
                Foreground = OzilTheme.Muted, FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 8, 0, 0),
            });
        }

        void ToolsPage()
        {
            _content.Children.Add(Section("Routing & Conversion"));
            _content.Children.Add(Grid(2,
                Tile("convert", "Convert lines", () => Run("OFCONVERT"), tip: "Convert Line / Polyline selections to OFluid runs"),
                Tile("join", "Join runs", () => Run("OFJOIN"), tip: "Join two open run ends with elbow or bridge"),
                Tile("parallel", "Parallel rack", () => Run("OFMULTI"), tip: "Draw N parallel runs with fixed spacing"),
                Tile("offset", "Offset / jump", () => Run("OFOFFSET"), tip: "45 deg / 90 deg plan offset or vertical jump"),
                Tile("crossing", "Crossing break", () => Run("OFBREAK"), tip: "Dash lower run under upper crossing"),
                Tile("flex", "Flex duct", () => Run("OFFLEX"), tip: "Draw corrugated flexible duct"),
                Tile("flip", "Flip", () => Run("OFFLIP"), tip: "Flip valve flow, actuator, elbow, shoe, or reducer")));

            _content.Children.Add(Section("Modify Runs"));
            _content.Children.Add(Grid(2,
                Tile("size", "Resize", () => Run("OFSIZE"), tip: "Change size of selected runs"),
                Tile("system", "System", () => Run("OFSYSTEM"), tip: "Change system of selected runs"),
                Tile("elev", "Elev / slope", () => Run("OFELEV"), tip: "Set elevation, slope, and insulation"),
                Tile("tag", "Tag", () => Run("OFTAG"), tip: "Toggle tag, suffix, or MLeader"),
                Tile("split", "Split", () => Run("OFSPLIT"), tip: "Split a run in two"),
                Tile("remove", "Remove event", () => Run("OFVREMOVE"), tip: "Remove nearest rise/drop, cap, or valve")));

            _content.Children.Add(Section("Quantities & Drawing"));
            _content.Children.Add(Grid(2,
                Tile("boq", "BOQ / Excel", () => Run("OFBOQ"), tip: "Generate Bill of Quantities (Table, .xlsx, CSV)"),
                Tile("check", "QA check", () => Run("OFCHECK"), tip: "Check conflicts, near-misses, overlaps, open ends"),
                Tile("grey", "Grey arch", () => Run("OFGREY"), tip: "Grey architecture layers with restore"),
                Tile("units", "Units / scale", () => Run("OFUNITS"), tip: "Set drawing units and plot scale"),
                Tile("info", "Run info", () => Run("OFINFO"), tip: "Inspect selected run data"),
                Tile("rebuild", "Rebuild all", () => Run("OFREGEN"), tip: "Rebuild every pipe, duct, fitting, and tag"),
                Tile("catalog", "Reload cats", () => Run("OFCATALOG"), tip: "Reload catalogues and refresh fitting blocks")));
        }

        void ValvesPage()
        {
            var s = Settings.Current;
            var activeFam = string.IsNullOrEmpty(_valveFilter) ? s.FamilyId : _valveFilter;
            var fam = Catalog.Get(activeFam);

            _content.Children.Add(Section("Material filter"));
            _content.Children.Add(Wrap(Catalog.Families.Select(f =>
                (UIElement)Chip(f.Id, f.Id == activeFam, () => { _valveFilter = f.Id; Refresh(); }, tip: f.Name)).ToArray()));

            var list = fam == null ? new System.Collections.Generic.List<ValveType>() : ValveCatalog.For(fam.Id).ToList();
            _content.Children.Add(Section(fam == null ? "Valves" : $"Valves for {fam.ShortName}"));
            if (list.Count == 0)
            {
                _content.Children.Add(new TextBlock { Text = "No valves listed for this material.", Foreground = OzilTheme.Muted, Margin = new Thickness(2, 0, 0, 0) });
                return;
            }
            foreach (var v in list)
            {
                var b = Tile("valve", v.Name, () => Run("OFVALVE " + v.Id), tip: $"{v.Name} - pick straight points on runs");
                b.Margin = new Thickness(0, 0, 0, 5);
                _content.Children.Add(b);
            }
        }

        void OptionsPage()
        {
            var s = Settings.Current;
            _content.Children.Add(Section("Drawing Units & Scale"));
            void SetDocUnit(string mode)
            {
                if (string.Equals(_docUnitMode, mode, StringComparison.OrdinalIgnoreCase)) return;
                Change(() =>
                {
                    _docUnitMode = mode;
                    SaveDrawingUnitsIfOpen(_docUnitMode, _docPlotScale, regen: true);
                });
            }
            _content.Children.Add(Grid(4,
                Chip("Auto", string.Equals(_docUnitMode, "Auto", StringComparison.OrdinalIgnoreCase), () => SetDocUnit("Auto")),
                Chip("mm", string.Equals(_docUnitMode, "mm", StringComparison.OrdinalIgnoreCase), () => SetDocUnit("mm")),
                Chip("cm", string.Equals(_docUnitMode, "cm", StringComparison.OrdinalIgnoreCase), () => SetDocUnit("cm")),
                Chip("m", string.Equals(_docUnitMode, "m", StringComparison.OrdinalIgnoreCase), () => SetDocUnit("m"))));

            _content.Children.Add(new TextBlock { Text = "Plot scale (1 : N)", Foreground = OzilTheme.Muted, FontSize = 11, Margin = new Thickness(2, 6, 0, 4) });
            _content.Children.Add(Input(_docPlotScale.ToString("0", CultureInfo.InvariantCulture), v =>
            {
                if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double ps) && ps > 0
                    && Math.Abs(ps - _docPlotScale) >= 1e-6)
                    Change(() =>
                    {
                        _docPlotScale = ps;
                        s.PlotScale = ps;
                        SaveDrawingUnitsIfOpen(_docUnitMode, _docPlotScale, regen: true);
                        Settings.Save();
                    });
            }, "Plot scale denominator (e.g. 50, 100, 200)"));

            _content.Children.Add(new TextBlock { Text = "Wall clearance offset (mm)", Foreground = OzilTheme.Muted, FontSize = 11, Margin = new Thickness(2, 4, 0, 4) });
            _content.Children.Add(Input(s.WallOffsetMm.ToString("0.#", CultureInfo.InvariantCulture), v =>
            {
                if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double o) && o >= 0)
                    Change(() => { s.WallOffsetMm = o; Settings.Save(); });
            }, "Offset distance used with Left/Right justification"));

            _content.Children.Add(Section("Technical Colours"));
            _content.Children.Add(Grid(2,
                Chip("Screen (dark)", s.ColorTone == "Screen", () => Change(() => { s.ColorTone = "Screen"; Settings.Save(); })),
                Chip("Paper (white)", s.ColorTone == "Paper", () => Change(() => { s.ColorTone = "Paper"; Settings.Save(); }))));

            _content.Children.Add(Section("Tags"));
            _content.Children.Add(Toggle("Auto-tag new runs", s.AutoTag, v => Change(() => { s.AutoTag = v; Settings.Save(); })));
            _content.Children.Add(Toggle("Use MLeader tags", s.UseMLeader, v => Change(() => { s.UseMLeader = v; Settings.Save(); })));
            _content.Children.Add(Toggle("Show elevation in tags", s.TagShowElevation, v => Change(() => { s.TagShowElevation = v; Settings.Save(); })));
            _content.Children.Add(new TextBlock { Text = "Tag paper height (mm, 0 override = auto)", Foreground = OzilTheme.Muted, FontSize = 11, Margin = new Thickness(2, 4, 0, 4) });
            _content.Children.Add(Input(s.TagPaperHeightMm.ToString("0.##", CultureInfo.InvariantCulture), v =>
            {
                if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double h) && h > 0)
                    Change(() => { s.TagPaperHeightMm = h; s.TagHeight = 0; Settings.Save(); });
            }, "Printed text height on sheet (e.g. 2.2 mm = 220 mm at 1:100)"));

            _content.Children.Add(new TextBlock { Text = "Tag suffix", Foreground = OzilTheme.Muted, FontSize = 11, Margin = new Thickness(2, 4, 0, 4) });
            _content.Children.Add(Input(s.TagSuffix, v => Change(() => { s.TagSuffix = v.Trim(); Settings.Save(); }), "Added after size, system, slope, and elevation"));

            _content.Children.Add(Section("Display & Standards"));
            _content.Children.Add(Toggle("Show centrelines", s.ShowCenterline, v => Change(() =>
            {
                s.ShowCenterline = v; Settings.Save();
                var doc = AcApp.DocumentManager.MdiActiveDocument;
                if (doc != null) Commands.ApplyCenterlineVisibility(doc);
            })));
            _content.Children.Add(Toggle("Show insulation envelope", s.ShowInsulation, v => Change(() => { s.ShowInsulation = v; Settings.Save(); })));
            _content.Children.Add(Toggle("Mitered duct elbows (new runs)", s.DuctMitered, v => Change(() => { s.DuctMitered = v; Settings.Save(); })));
            _content.Children.Add(Toggle("Drainage 45 deg wye + elbow", s.DrainageWye90, v => Change(() => { s.DrainageWye90 = v; Settings.Save(); })));
        }
    }
}
