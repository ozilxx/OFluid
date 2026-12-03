using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OFluid
{
    /// <summary>Line icons (24x24 grid) shared by the palette and the ribbon.</summary>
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
            ["Plumbing"] = "M12,3 C12,3 5,11 5,15 A7,7 0 0 0 19,15 C19,11 12,3 12,3 Z",
            ["Drainage"] = "M5,3 V11 A5,5 0 0 0 10,16 H20 M16,12 L20,16 L16,20",
            ["Fire Fighting"] = "M12,3 C14,7 18,9 18,14 A6,6 0 0 1 6,14 C6,11 8,9 9,8 C9,11 11,12 12,11 C13,9 12,6 12,3 Z",
            ["HVAC"] = "M10,12 A2,2 0 1 0 14,12 A2,2 0 1 0 10,12 M12,10 C10,6 11,3 14,3 C17,3 16,8 12,10 M14,12 C18,10 21,11 21,14 C21,17 16,16 14,12 M12,14 C14,18 13,21 10,21 C7,21 8,16 12,14 M10,12 C6,14 3,13 3,10 C3,7 8,8 10,12",
        };

        public static Geometry Get(string key) =>
            Geometry.Parse(Data.TryGetValue(key, out var d) ? d : Data["info"]);

        /// <summary>A WPF shape for the palette.</summary>
        public static FrameworkElement Shape(string key, Brush stroke, double size = 20, double thickness = 1.7)
        {
            var p = new Path
            {
                Data = Get(key), Stroke = stroke, StrokeThickness = thickness,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Stretch = Stretch.None,
            };
            return new System.Windows.Controls.Viewbox { Width = size, Height = size, Child = new System.Windows.Controls.Canvas { Width = 24, Height = 24, Children = { p } } };
        }

        /// <summary>An image source for ribbon buttons.</summary>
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
