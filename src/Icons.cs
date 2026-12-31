using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OFluid
{
    /// <summary>
    /// Official Ozil Horizon O marks (exact SVG geometry from ozil-brand/logo/) and
    /// 24x24 line icons shared by the palette and ribbon.
    /// </summary>
    public static class Icons
    {
        static readonly Dictionary<string, string> Data = new()
        {
            ["draw"] = "M2,8 H17 M2,16 H17 M12,12 H21 M18,9 L21,12 L18,15",
            ["elbowUp"] = "M3,15 H12 V4 M8,8 L12,4 L16,8 M3,19 H16 V12",
            ["elbowDown"] = "M3,9 H12 V20 M8,16 L12,20 L16,16 M3,5 H16 V12",
            ["teeUp"] = "M2,15 H22 M2,19 H22 M12,15 V4 M8,8 L12,4 L16,8",
            ["teeDown"] = "M2,5 H22 M2,9 H22 M12,9 V20 M8,16 L12,20 L16,16",
            ["remove"] = "M4,7 H20 M9,7 V4 H15 V7 M6,7 L7,21 H17 L18,7 M10,11 V17 M14,11 V17",
            ["split"] = "M2,9 H9 M2,15 H9 M15,9 H22 M15,15 H22 M12,4 V20",
            ["size"] = "M3,12 H21 M7,8 L3,12 L7,16 M17,8 L21,12 L17,16 M3,4 V20 M21,4 V20",
            ["system"] = "M12,3 A9,9 0 1 1 11.99,3 M12,8 A4,4 0 1 1 11.99,8",
            ["tag"] = "M3,3 H11 L21,13 L13,21 L3,11 Z M7,7 H8 V8 H7 Z",
            ["info"] = "M12,3 A9,9 0 1 1 11.99,3 M12,11 V17 M12,7 V8.5",
            ["rebuild"] = "M19,8 A8,8 0 1 0 20,13 M19,3 V8 H14",
            ["settings"] = "M12,8 A4,4 0 1 1 11.99,8 M12,2 V5 M12,19 V22 M2,12 H5 M19,12 H22 M4.9,4.9 L7,7 M17,17 L19.1,19.1 M4.9,19.1 L7,17 M17,7 L19.1,4.9",
            ["palette"] = "M3,4 H21 V20 H3 Z M9,4 V20 M12,8 H18 M12,12 H18 M12,16 H16",
            ["catalog"] = "M4,4 H10 A2,2 0 0 1 12,6 V20 A2,2 0 0 0 10,18 H4 Z M20,4 H14 A2,2 0 0 0 12,6 V20 A2,2 0 0 1 14,18 H20 Z",
            ["valve"] = "M3,8 L12,13 L3,18 Z M21,8 L12,13 L21,18 Z M12,13 V5 M8,5 H16",
            ["riserTee"] = "M2,12 H7.5 M12,7.5 A4.5,4.5 0 1 1 11.99,7.5 M8.8,8.8 L15.2,15.2 M15.2,8.8 L8.8,15.2",
            ["layers"] = "M12,3 L21,8 L12,13 L3,8 Z M3,12 L12,17 L21,12 M3,16 L12,21 L21,16",
            // New v2 tool icons
            ["convert"] = "M3,12 H10 M14,8 H21 M14,16 H21 M9,8 L13,12 L9,16",
            ["match"] = "M19,5 L14,10 M15,4 L20,9 M13,9 L5,17 L4,20 L7,19 L15,11",
            ["flip"] = "M7,4 L3,8 L7,12 M3,8 H18 M17,20 L21,16 L17,12 M21,16 H6",
            ["offset"] = "M2,16 H7 L12,8 H22 M2,20 H8 L13,12 H22",
            ["crossing"] = "M12,2 V22 M2,12 H8 M16,12 H22 M10,12 H11.5 M12.5,12 H14",
            ["flex"] = "M2,9 L5,15 L8,9 L11,15 L14,9 L17,15 L20,9 L22,12",
            ["cap"] = "M2,8 H14 V16 H2 M14,8 A4,4 0 0 1 14,16",
            ["parallel"] = "M3,6 H21 M3,12 H21 M3,18 H21",
            ["boq"] = "M4,4 H20 V20 H4 Z M4,9 H20 M4,14 H20 M10,4 V20",
            ["elev"] = "M4,18 H20 M12,18 V5 M8,9 L12,5 L16,9",
            ["units"] = "M3,15 H21 M3,10 V15 M9,12 V15 M15,12 V15 M21,10 V15",
            // v2.1 tool icons
            ["join"] = "M3,7 H12 V21 M12,12 H21 M7,7 H12 V12",
            ["check"] = "M12,3 A9,9 0 1 1 11.99,3 M8,12.5 L10.8,15.2 L16.2,9.2",
            ["grey"] = "M4,4 H20 V20 H4 Z M4,12 L12,4 M4,20 L20,4 M12,20 L20,12",
            // Disciplines (approved Ozil naming)
            ["Water Supply"] = "M12,3 C12,3 5,11 5,15 A7,7 0 0 0 19,15 C19,11 12,3 12,3 Z",
            ["Drainage"] = "M5,3 V11 A5,5 0 0 0 10,16 H20 M16,12 L20,16 L16,20",
            ["Firefighting"] = "M12,3 C14,7 18,9 18,14 A6,6 0 0 1 6,14 C6,11 8,9 9,8 C9,11 11,12 12,11 C13,9 12,6 12,3 Z",
            ["HVAC"] = "M10,12 A2,2 0 1 0 14,12 A2,2 0 1 0 10,12 M12,10 C10,6 11,3 14,3 C17,3 16,8 12,10 M14,12 C18,10 21,11 21,14 C21,17 16,16 14,12 M12,14 C14,18 13,21 10,21 C7,21 8,16 12,14 M10,12 C6,14 3,13 3,10 C3,7 8,8 10,12",
        };

        // Exact paths from ozil-brand/logo/ozil-mark-dark.svg (viewBox 164.8 x 103)
        const string MarkRingPath = "F0 M30.900000000000006,51.5 A51.5,51.5 0 1,0 133.9,51.5 A51.5,51.5 0 1,0 30.900000000000006,51.5 Z M45.900000000000006,51.5 A36.5,46.5 0 1,0 118.9,51.5 A36.5,46.5 0 1,0 45.900000000000006,51.5 Z";
        // Exact paths from ozil-brand/logo/ozil-mark-small-dark.svg (below 32 px)
        const string MarkSmallRingPath = "F0 M30.900000000000006,51.5 A51.5,51.5 0 1,0 133.9,51.5 A51.5,51.5 0 1,0 30.900000000000006,51.5 Z M52.900000000000006,51.5 A29.5,41.5 0 1,0 111.9,51.5 A29.5,41.5 0 1,0 52.900000000000006,51.5 Z";

        // Exact paths from ozil-brand/logo/ozil-lockup-dark.svg (viewBox 711 x 170)
        const string LockupRingPath = "F0 M51.0,50.0 A85.0,85.0 0 1,0 221.0,50.0 A85.0,85.0 0 1,0 51.0,50.0 Z M68.25,50.0 A67.75,79.25 0 1,0 203.75,50.0 A67.75,79.25 0 1,0 68.25,50.0 Z";
        const string LockupOPath = "F0 M0.0,50 A51.5,51.5 0 1,0 103.0,50 A51.5,51.5 0 1,0 0.0,50 Z M15.0,50 A36.5,46.5 0 1,0 88.0,50 A36.5,46.5 0 1,0 15.0,50 Z";
        const string LockupZPath = "M133.0,0 L203.0,0 L203.0,5 L133.0,5 Z M133.0,95 L203.0,95 L203.0,100 L133.0,100 Z M186.0,4.5 L203.0,4.5 L150.0,95.5 L133.0,95.5 Z M133.0,0 L135.6,0 L135.6,12 Q134.3,6 133.0,7 Z M203.0,100 L200.4,100 L200.4,88 Q201.7,94 203.0,93 Z";
        const string LockupIPath = "M241.0,0 L266.0,0 Q261.0,1.5 261.0,14 L261.0,86 Q261.0,98.5 266.0,100 L241.0,100 Q246.0,98.5 246.0,86 L246.0,14 Q246.0,1.5 241.0,0 Z";
        const string LockupL1Path = "M306.0,0 L331.0,0 Q326.0,1.5 326.0,14 L326.0,100 L311.0,100 L311.0,14 Q311.0,1.5 306.0,0 Z";
        const string LockupL2Path = "M311.0,95 L364.0,95 L364.0,100 L306.0,100 Q311.0,98.5 311.0,95 Z M364.0,100 L361.4,100 L361.4,88 Q362.7,94 364.0,93 Z";

        public static Geometry Get(string key) =>
            Geometry.Parse(Data.TryGetValue(key, out var d) ? d : Data["info"]);

        /// <summary>Official Ozil Horizon O mark (WPF Viewbox) using exact SVG geometry.</summary>
        public static FrameworkElement OzilMark(double height = 22)
        {
            bool small = height < 32;
            var cv = new Canvas { Width = 164.8, Height = 103.0 };
            cv.Children.Add(new Path { Data = Geometry.Parse(small ? MarkSmallRingPath : MarkRingPath), Fill = OzilTheme.Text });
            var bar = new Rectangle
            {
                Width = 164.8,
                Height = small ? 7.0 : 2.4,
                RadiusX = small ? 3.5 : 1.2,
                RadiusY = small ? 3.5 : 1.2,
                Fill = OzilTheme.Text,
            };
            Canvas.SetLeft(bar, 0);
            Canvas.SetTop(bar, small ? 67.93548387096774 : 70.23548387096774);
            cv.Children.Add(bar);

            double r = small ? 13.0 : 8.5;
            double cx = small ? 118.98921368019566 : 122.59384553604285;
            double cy = 71.43548387096774;
            var dot = new Ellipse { Width = r * 2, Height = r * 2, Fill = OzilTheme.Claret };
            Canvas.SetLeft(dot, cx - r);
            Canvas.SetTop(dot, cy - r);
            cv.Children.Add(dot);

            return new Viewbox { Height = height, Stretch = Stretch.Uniform, Child = cv };
        }

        /// <summary>Official Ozil horizontal lockup (mark + wordmark C) using exact SVG geometry.</summary>
        public static FrameworkElement OzilLockup(double height = 20)
        {
            var markGroup = new Canvas { Width = 711.0, Height = 170.0 };
            var left = new Canvas();
            Canvas.SetTop(left, 35.0);
            left.Children.Add(new Path { Data = Geometry.Parse(LockupRingPath), Fill = OzilTheme.Text });
            var bar = new Rectangle { Width = 272.0, Height = 2.76, RadiusX = 1.38, RadiusY = 1.38, Fill = OzilTheme.Text };
            Canvas.SetLeft(bar, 0);
            Canvas.SetTop(bar, 81.52322580645162);
            left.Children.Add(bar);
            double r = 9.775;
            var dot = new Ellipse { Width = r * 2, Height = r * 2, Fill = OzilTheme.Claret };
            Canvas.SetLeft(dot, 205.97721968133197 - r);
            Canvas.SetTop(dot, 82.90322580645162 - r);
            left.Children.Add(dot);

            var word = new Canvas();
            Canvas.SetLeft(word, 347.0);
            word.Children.Add(new Path { Data = Geometry.Parse(LockupOPath), Fill = OzilTheme.Text });
            word.Children.Add(new Path { Data = Geometry.Parse(LockupZPath), Fill = OzilTheme.Text });
            word.Children.Add(new Path { Data = Geometry.Parse(LockupIPath), Fill = OzilTheme.Text });
            word.Children.Add(new Path { Data = Geometry.Parse(LockupL1Path), Fill = OzilTheme.Text });
            word.Children.Add(new Path { Data = Geometry.Parse(LockupL2Path), Fill = OzilTheme.Text });
            left.Children.Add(word);

            markGroup.Children.Add(left);
            return new Viewbox { Height = height, Stretch = Stretch.Uniform, Child = markGroup };
        }

        /// <summary>Official Ozil Horizon O mark for AutoCAD Ribbon (frozen DrawingImage).</summary>
        public static ImageSource OzilMarkImage()
        {
            const double scale = 24.0 / 164.8;
            var outer = new DrawingGroup();
            outer.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));

            var mark = new DrawingGroup();
            var tr = new TransformGroup();
            tr.Children.Add(new TranslateTransform(0, 30.9));
            tr.Children.Add(new ScaleTransform(scale, scale));
            mark.Transform = tr;
            mark.Children.Add(new GeometryDrawing(OzilTheme.Text, null, Geometry.Parse(MarkSmallRingPath)));
            mark.Children.Add(new GeometryDrawing(OzilTheme.Text, null, new RectangleGeometry(new Rect(0, 67.935, 164.8, 7.0), 3.5, 3.5)));
            mark.Children.Add(new GeometryDrawing(OzilTheme.Claret, null, new EllipseGeometry(new Point(118.989, 71.435), 13.0, 13.0)));
            outer.Children.Add(mark);

            var img = new DrawingImage(outer);
            img.Freeze();
            return img;
        }

        public static FrameworkElement Shape(string key, Brush stroke, double size = 18, double thickness = 1.6)
        {
            var p = new Path
            {
                Data = Get(key), Stroke = stroke, StrokeThickness = thickness,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Stretch = Stretch.None,
            };
            return new Viewbox { Width = size, Height = size, Child = new Canvas { Width = 24, Height = 24, Children = { p } } };
        }

        public static ImageSource Image(string key, Color color)
        {
            var pen = new Pen(new SolidColorBrush(color), 1.8) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            var g = new DrawingGroup();
            g.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
            g.Children.Add(new GeometryDrawing(null, pen, Get(key)));
            var img = new DrawingImage(g);
            img.Freeze();
            return img;
        }
    }
}
