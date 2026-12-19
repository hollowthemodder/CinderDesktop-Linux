using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Path = Avalonia.Controls.Shapes.Path;

namespace AgentCode;

/// <summary>Resolution-independent 24x24 vector SVG paths so Linux never falls back to missing Windows icon fonts.</summary>
public static class Icons
{
    public const string Menu       = "M3 6h18v1.5H3V6zm0 5.25h18v1.5H3v-1.5zm0 5.25h18V18H3v-1.5z";
    public const string Sidebar    = "M4 4h16a2 2 0 012 2v12a2 2 0 01-2 2H4a2 2 0 01-2-2V6a2 2 0 012-2zm0 1.5a.5.5 0 00-.5.5v12a.5.5 0 00.5.5h4.5v-13H4zm6 0v13h10a.5.5 0 00.5-.5V6a.5.5 0 00-.5-.5H10z";
    public const string Back       = "M15.3 5.3a1 1 0 010 1.4L10.4 12l4.9 5.3a1 1 0 11-1.4 1.4l-5.6-6a1 1 0 010-1.4l5.6-6a1 1 0 011.4 0z";
    public const string Forward    = "M8.7 18.7a1 1 0 010-1.4L13.6 12 8.7 6.7a1 1 0 011.4-1.4l5.6 6a1 1 0 010 1.4l-5.6 6a1 1 0 01-1.4 0z";
    public const string Search     = "M10.5 3.5a7 7 0 104.37 12.46l4.33 4.34a.9.9 0 001.28-1.28l-4.34-4.33A7 7 0 0010.5 3.5zm0 1.7a5.3 5.3 0 110 10.6 5.3 5.3 0 010-10.6z";
    public const string NewChat    = "M14.8 3.6a2.1 2.1 0 013 0l2.6 2.6a2.1 2.1 0 010 3L9.4 20.2a1.5 1.5 0 01-.7.4l-4.5 1.1a.8.8 0 01-.97-.97l1.1-4.5c.07-.27.2-.51.4-.7L14.8 3.6zm1.9 1.1a.6.6 0 00-.85 0l-1.5 1.5 3.45 3.45 1.5-1.5a.6.6 0 000-.85l-2.6-2.6zm-3.45 2.6L5.8 14.75l-.7 2.85 2.85-.7 7.45-7.45-2.15-2.15z";
    public const string Plus       = "M12 4.5a.9.9 0 01.9.9v5.7h5.7a.9.9 0 110 1.8h-5.7v5.7a.9.9 0 11-1.8 0v-5.7H5.4a.9.9 0 110-1.8h5.7V5.4a.9.9 0 01.9-.9z";
    public const string ChevRight  = "M9.5 6.5l5.5 5.5-5.5 5.5-1.1-1.1 4.4-4.4-4.4-4.4 1.1-1.1z";
    public const string ChevDown   = "M6.5 9.5l5.5 5.5 5.5-5.5-1.1-1.1-4.4 4.4-4.4-4.4-1.1 1.1z";
    public const string Folder     = "M3.5 5A1.5 1.5 0 015 3.5h4.4c.4 0 .78.16 1.06.44l1.56 1.56H19A1.5 1.5 0 0120.5 7v11A1.5 1.5 0 0119 19.5H5A1.5 1.5 0 013.5 18V5zm1.5 0v13h14V7h-7.6l-1.8-1.8H5z";
    public const string Library    = "M4 4.5h6.5v6.5H4V4.5zm1.5 1.5v3.5H9V6H5.5zm8-1.5H20v6.5h-6.5V4.5zm1.5 1.5v3.5h3.5V6H15zM4 13.5h6.5V20H4v-6.5zm1.5 1.5v3.5H9V15H5.5zm8-1.5H20V20h-6.5v-6.5zm1.5 1.5v3.5h3.5V15H15z";
    public const string Globe      = "M12 2.5a9.5 9.5 0 100 19 9.5 9.5 0 000-19zm6.4 5.5h-2.9a12.5 12.5 0 00-1.4-3.5A8 8 0 0118.4 8zM12 4.1c.9 1.1 1.6 2.4 2 3.9h-4c.4-1.5 1.1-2.8 2-3.9zM4.4 14a8 8 0 010-4h3.3a15 15 0 000 4H4.4zm1.2 2h2.9a12.5 12.5 0 001.4 3.5A8 8 0 015.6 16zm2.9-8H5.6a8 8 0 014.3-3.5A12.5 12.5 0 008.5 8zM12 19.9c-.9-1.1-1.6-2.4-2-3.9h4c-.4 1.5-1.1 2.8-2 3.9zm2.3-5.9H9.7a13 13 0 010-4h4.6a13 13 0 010 4zm-.2 5.5a12.5 12.5 0 001.4-3.5h2.9a8 8 0 01-4.3 3.5zM16.3 14a15 15 0 000-4h3.3a8 8 0 010 4h-3.3z";
    public const string SendArrow  = "M12 4.5a.9.9 0 01.64.26l5.5 5.5a.9.9 0 11-1.28 1.28L12.9 7.57V19a.9.9 0 11-1.8 0V7.57l-3.96 3.97a.9.9 0 11-1.28-1.28l5.5-5.5A.9.9 0 0112 4.5z";
    public const string StopSquare = "M7 7h10v10H7V7z";
    public const string Settings   = "M19.14 12.94a7.9 7.9 0 000-1.88l2.03-1.58a.48.48 0 00.12-.61l-1.92-3.32a.49.49 0 00-.59-.22l-2.39.96a7.3 7.3 0 00-1.62-.94l-.36-2.54a.48.48 0 00-.48-.41h-3.84a.48.48 0 00-.48.41l-.36 2.54a7.3 7.3 0 00-1.62.94l-2.39-.96a.48.48 0 00-.59.22L2.7 8.87a.48.48 0 00.12.61l2.03 1.58a7.9 7.9 0 000 1.88L2.82 14.52a.48.48 0 00-.12.61l1.92 3.32c.12.22.37.29.59.22l2.39-.96c.5.38 1.05.7 1.62.94l.36 2.54c.05.24.25.41.48.41h3.84c.24 0 .44-.17.48-.41l.36-2.54c.58-.24 1.12-.56 1.62-.94l2.39.96c.22.08.47 0 .59-.22l1.92-3.32a.48.48 0 00-.12-.61l-2.03-1.58zM12 15.6A3.6 3.6 0 1115.6 12 3.6 3.6 0 0112 15.6z";
    public const string Computer   = "M3.5 5A1.5 1.5 0 015 3.5h14A1.5 1.5 0 0120.5 5v10a1.5 1.5 0 01-1.5 1.5h-6.2V18H16a.75.75 0 010 1.5H8A.75.75 0 018 18h3.2v-1.5H5A1.5 1.5 0 013.5 15V5zm1.5 0v10h14V5H5z";
    public const string ChatBubble = "M4.5 4h15A1.5 1.5 0 0121 5.5v10a1.5 1.5 0 01-1.5 1.5H8.6l-3.8 3.2A.5.5 0 014 19.8V5.5A1.5 1.5 0 015.5 4h-1zm1 1.5v12.2l2.4-2a.75.75 0 01.5-.2h11.1v-10H5.5z";
    public const string CodeGlyph  = "M8.3 16.7L3.6 12l4.7-4.7 1.1 1.1L5.8 12l3.6 3.6-1.1 1.1zm7.4 0l-1.1-1.1 3.6-3.6-3.6-3.6 1.1-1.1L20.4 12l-4.7 4.7z";
    public const string Terminal   = "M3.5 5A1.5 1.5 0 015 3.5h14A1.5 1.5 0 0120.5 5v14a1.5 1.5 0 01-1.5 1.5H5A1.5 1.5 0 013.5 19V5zm1.5 0v14h14V5H5zm2.4 3.4l4.1 3.6-4.1 3.6-1-1.1L9.3 12 6.4 9.5l1-1.1zM12 15.2h5v1.5h-5v-1.5z";
    public const string Check      = "M9.5 16.5L5 12l1.2-1.2 3.3 3.3 8.3-8.3L19 7l-9.5 9.5z";
    public const string Close      = "M18.3 5.7L12 12l6.3 6.3-1.2 1.2L10.8 13.2 4.5 19.5 3.3 18.3 9.6 12 3.3 5.7 4.5 4.5l6.3 6.3 6.3-6.3 1.2 1.2z";
    public const string Copy       = "M9 3.5h9.5A1.5 1.5 0 0120 5v11.5a1.5 1.5 0 01-1.5 1.5H9A1.5 1.5 0 017.5 16.5V5A1.5 1.5 0 019 3.5zm0 1.5v11.5h9.5V5H9zM5.5 7.5v11h10V20H5.5A1.5 1.5 0 014 18.5v-11h1.5z";
    public const string Redo       = "M17.6 6.4A7.5 7.5 0 1019.3 14h-1.6a6 6 0 11-1.2-6.5L13.5 10.5H20V4l-2.4 2.4z";
    public const string Edit       = "M14.8 3.6a2.1 2.1 0 013 0l2.6 2.6a2.1 2.1 0 010 3L9.4 20.2a1.5 1.5 0 01-.7.4l-4.5 1.1a.8.8 0 01-.97-.97l1.1-4.5c.07-.27.2-.51.4-.7L14.8 3.6zm1.9 1.1a.6.6 0 00-.85 0l-1.5 1.5 3.45 3.45 1.5-1.5a.6.6 0 000-.85l-2.6-2.6zm-3.45 2.6L5.8 14.75l-.7 2.85 2.85-.7 7.45-7.45-2.15-2.15z";
    public const string Spark      = "M12 2.5l1.9 6.2 6.1 1.8-6.1 1.8L12 18.5l-1.9-6.2L4 10.5l6.1-1.8L12 2.5zm6.5 13l.9 2.6 2.6.9-2.6.9-.9 2.6-.9-2.6-2.6-.9 2.6-.9.9-2.6z";
    public const string Music      = "M12 3v10.55A4 4 0 1014 17V7h4V3h-6z";
    public const string Sliders    = "M4 6h7v2H4V6zm11 0h5v2h-5V6zm-3-2h2v6h-2V4zM4 11h11v2H4v-2zm14-2h2v6h-2V9zm-2 2h6v2h-6v-2zM4 16h5v2H4v-2zm9 0h7v2h-7v-2zm-3-2h2v6h-2v-6z";
    public const string DiffDoc    = "M6 2h9l5 5v15a1 1 0 01-1 1H6a1 1 0 01-1-1V3a1 1 0 011-1zm8 1.5V8h4.5L14 3.5zM9 11v2h2v2h2v-2h2v-2h-2V9h-2v2H9zm0 6v2h6v-2H9z";
    public const string Key        = "M12.65 10A6 6 0 107 18a5.98 5.98 0 005.65-4H17v3h2v-3h2v-4h-8.35zM7 14a2 2 0 110-4 2 2 0 010 4z";
    public const string Trash      = "M6 7h12l-1 13a2 2 0 01-2 1.8H9A2 2 0 017 20L6 7zm3-4h6l1 2H8l1-2zM4 5h16v2H4V5z";
    public const string Palette    = "M12 2a10 10 0 000 20c1.6 0 2.5-1 2.5-2.2 0-.6-.2-1.1-.6-1.5-.4-.4-.6-.9-.6-1.5 0-1.1.9-2 2-2h2.2c2.5 0 4.5-2 4.5-4.5C22 6 17.5 2 12 2zM6.5 12a1.5 1.5 0 110-3 1.5 1.5 0 010 3zm3-4a1.5 1.5 0 110-3 1.5 1.5 0 010 3zm5 0a1.5 1.5 0 110-3 1.5 1.5 0 010 3zm3 4a1.5 1.5 0 110-3 1.5 1.5 0 010 3z";

    public static Path Make(string data, double size = 15, IBrush brush = null)
    {
        var p = new Path
        {
            Data = StreamGeometry.Parse(data),
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (brush != null) p.Fill = brush;
        else CTheme.Bind(p, Shape.FillProperty, "Text");
        return p;
    }

    public static Path Muted(string data, double size = 14)
    {
        var p = Make(data, size);
        CTheme.Bind(p, Shape.FillProperty, "Muted");
        return p;
    }

    public static Path Accent(string data, double size = 15)
    {
        var p = Make(data, size);
        CTheme.Bind(p, Shape.FillProperty, "Accent");
        return p;
    }
}
