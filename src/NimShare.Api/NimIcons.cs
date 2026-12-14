namespace NimShare.Api;

/// <summary>
/// Richtung B (14.12.2026): gemeinsame Linien-Icons (24er Raster, 1,7er Strich) für alle
/// Ansichten, statt Emojis. In Razor: <c>@NimIcons.Svg("trash")</c>; in JS: <c>NI.trash</c>
/// (siehe <c>_Layout.cshtml</c>).
/// </summary>
public static class NimIcons
{
    public static readonly IReadOnlyDictionary<string, string> Paths = new Dictionary<string, string>
    {
        ["grid"] = "<rect x=\"3\" y=\"3\" width=\"7.5\" height=\"7.5\" rx=\"1.5\"/><rect x=\"13.5\" y=\"3\" width=\"7.5\" height=\"7.5\" rx=\"1.5\"/><rect x=\"3\" y=\"13.5\" width=\"7.5\" height=\"7.5\" rx=\"1.5\"/><rect x=\"13.5\" y=\"13.5\" width=\"7.5\" height=\"7.5\" rx=\"1.5\"/>",
        ["folder"] = "<path d=\"M3 7.5A2.5 2.5 0 0 1 5.5 5H9l2 2.2h7.5A2.5 2.5 0 0 1 21 9.7v7.8a2.5 2.5 0 0 1-2.5 2.5h-13A2.5 2.5 0 0 1 3 17.5z\"/>",
        ["user"] = "<circle cx=\"12\" cy=\"8\" r=\"4\"/><path d=\"M4.5 20.5a7.5 7.5 0 0 1 15 0\"/>",
        ["globe"] = "<circle cx=\"12\" cy=\"12\" r=\"9\"/><path d=\"M3 12h18M12 3c2.6 2.6 3.8 5.6 3.8 9s-1.2 6.4-3.8 9M12 3C9.4 5.6 8.2 8.6 8.2 12s1.2 6.4 3.8 9\"/>",
        ["star"] = "<path d=\"M12 3.5l2.6 5.3 5.9.9-4.3 4.1 1 5.8L12 16.9l-5.2 2.7 1-5.8L3.5 9.7l5.9-.9z\"/>",
        ["users"] = "<circle cx=\"9\" cy=\"8\" r=\"3.5\"/><path d=\"M2.5 20a6.5 6.5 0 0 1 13 0M16 4.6a3.5 3.5 0 0 1 0 6.8M18 14.2a6.5 6.5 0 0 1 3.5 5.8\"/>",
        ["trash"] = "<path d=\"M4 6.5h16M9 6.5V4.5h6v2M6.5 6.5l1 13h9l1-13M10 10.5v5.5M14 10.5v5.5\"/>",
        ["link"] = "<g transform=\"rotate(-45 12 12)\"><rect x=\"2.5\" y=\"8.5\" width=\"11\" height=\"7\" rx=\"3.5\"/><rect x=\"10.5\" y=\"8.5\" width=\"11\" height=\"7\" rx=\"3.5\"/></g>",
        ["chart"] = "<path d=\"M4 20V11M10 20V5M16 20v-6M21 20H3\"/>",
        ["key"] = "<circle cx=\"8\" cy=\"15\" r=\"4.5\"/><path d=\"M11.2 11.8L20 3M16.5 6.5l2.5 2.5M14.5 8.5l2 2\"/>",
        ["list"] = "<path d=\"M9 6h11M9 12h11M9 18h11\"/><circle cx=\"4.5\" cy=\"6\" r=\".9\"/><circle cx=\"4.5\" cy=\"12\" r=\".9\"/><circle cx=\"4.5\" cy=\"18\" r=\".9\"/>",
        ["tag"] = "<path d=\"M20.3 13.2l-7.1 7.1a2 2 0 0 1-2.8 0L3.5 13.4V3.5h9.9l6.9 6.9a2 2 0 0 1 0 2.8z\"/><circle cx=\"8\" cy=\"8\" r=\"1.3\"/>",
        ["file"] = "<path d=\"M14 3H6.5A2.5 2.5 0 0 0 4 5.5v13A2.5 2.5 0 0 0 6.5 21h11a2.5 2.5 0 0 0 2.5-2.5V9z\"/><path d=\"M14 3v6h6\"/>",
        ["mail"] = "<rect x=\"3\" y=\"5\" width=\"18\" height=\"14\" rx=\"2.5\"/><path d=\"M3.5 7l8.5 6 8.5-6\"/>",
        ["pen"] = "<path d=\"M13 20h8M16.5 3.6a2.1 2.1 0 0 1 3 3L7.5 18.6 3.5 19.5l.9-4z\"/>",
        ["shield"] = "<path d=\"M12 3l7.5 3v5.5c0 4.6-3.2 8.1-7.5 9.5-4.3-1.4-7.5-4.9-7.5-9.5V6z\"/><path d=\"M9 12l2.2 2.2L15.5 10\"/>",
        ["plug"] = "<path d=\"M9 3v5M15 3v5M6.5 8h11v3.5a5.5 5.5 0 0 1-11 0zM12 17v4\"/>",
        ["bookmark"] = "<path d=\"M18.5 21L12 16.5 5.5 21V5.5A2.5 2.5 0 0 1 8 3h8a2.5 2.5 0 0 1 2.5 2.5z\"/>",
        ["bell"] = "<path d=\"M18 9.5a6 6 0 0 0-12 0c0 6.5-2.5 8-2.5 8h17S18 16 18 9.5M13.7 20.5a2 2 0 0 1-3.4 0\"/>",
        ["clock"] = "<circle cx=\"12\" cy=\"12\" r=\"9\"/><path d=\"M12 7v5l3.2 2\"/>",
        ["sparkles"] = "<path d=\"M11 3.5l1.7 4.8 4.8 1.7-4.8 1.7L11 16.5l-1.7-4.8L4.5 10l4.8-1.7zM18.5 14.5l.8 2.2 2.2.8-2.2.8-.8 2.2-.8-2.2-2.2-.8 2.2-.8z\"/>",
        ["lock"] = "<rect x=\"4.5\" y=\"10.5\" width=\"15\" height=\"10\" rx=\"2.5\"/><path d=\"M8 10.5V8a4 4 0 0 1 8 0v2.5\"/>",
        ["layout"] = "<rect x=\"3\" y=\"4\" width=\"18\" height=\"16\" rx=\"2.5\"/><path d=\"M3 9h18M9 9v11\"/>",
        ["code"] = "<path d=\"M8.5 7L3.5 12l5 5M15.5 7l5 5-5 5\"/>",
        ["briefcase"] = "<rect x=\"3\" y=\"7\" width=\"18\" height=\"13\" rx=\"2.5\"/><path d=\"M8.5 7V5a2 2 0 0 1 2-2h3a2 2 0 0 1 2 2v2M3 12.5h18\"/>",
        ["database"] = "<ellipse cx=\"12\" cy=\"5.5\" rx=\"7.5\" ry=\"2.5\"/><path d=\"M4.5 5.5v13c0 1.4 3.4 2.5 7.5 2.5s7.5-1.1 7.5-2.5v-13M4.5 12c0 1.4 3.4 2.5 7.5 2.5s7.5-1.1 7.5-2.5\"/>",
        ["chevron"] = "<path d=\"M6.5 9.5l5.5 5.5 5.5-5.5\"/>",
        ["server"] = "<rect x=\"3.5\" y=\"4\" width=\"17\" height=\"7\" rx=\"2\"/><rect x=\"3.5\" y=\"13\" width=\"17\" height=\"7\" rx=\"2\"/><path d=\"M7.5 7.5h.01M7.5 16.5h.01\"/>",
        ["copy"] = "<rect x=\"8.5\" y=\"8.5\" width=\"12\" height=\"12\" rx=\"2.5\"/><path d=\"M15.5 8.5V6A2.5 2.5 0 0 0 13 3.5H6A2.5 2.5 0 0 0 3.5 6v7A2.5 2.5 0 0 0 6 15.5h2.5\"/>",
        ["home"] = "<path d=\"M3.5 11L12 4l8.5 7M5.5 9.5V20h13V9.5\"/>",
        ["pin"] = "<path d=\"M12 17v4.5M8 3.5h8l-1.2 6 3.2 3V15H6v-2.5l3.2-3z\"/>",
        ["infinity"] = "<path d=\"M7 8.5c-2 0-3.5 1.6-3.5 3.5S5 15.5 7 15.5c3.5 0 6.5-7 10-7 2 0 3.5 1.6 3.5 3.5S19 15.5 17 15.5c-3.5 0-6.5-7-10-7z\"/>",
        ["upload"] = "<path d=\"M12 15V4M7.5 8.5L12 4l4.5 4.5\"/><path d=\"M3.5 14.5v3.5a2.5 2.5 0 0 0 2.5 2.5h12a2.5 2.5 0 0 0 2.5-2.5v-3.5\"/>",
        ["inbox"] = "<path d=\"M12 3v10M8 9.5l4 4 4-4\"/><path d=\"M3.5 14v4a2.5 2.5 0 0 0 2.5 2.5h12a2.5 2.5 0 0 0 2.5-2.5v-4\"/>",
        ["image"] = "<rect x=\"3\" y=\"4\" width=\"18\" height=\"16\" rx=\"2.5\"/><circle cx=\"9\" cy=\"10\" r=\"1.8\"/><path d=\"M21 16l-5-5-9 9\"/>",
        ["film"] = "<rect x=\"3\" y=\"4\" width=\"18\" height=\"16\" rx=\"2.5\"/><path d=\"M7.5 4v16M16.5 4v16M3 9h4.5M3 15h4.5M16.5 9H21M16.5 15H21\"/>",
        ["camera"] = "<path d=\"M4.5 7.5h3l1.5-2.5h6l1.5 2.5h3A1.5 1.5 0 0 1 21 9v9.5a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 18.5V9a1.5 1.5 0 0 1 1.5-1.5z\"/><circle cx=\"12\" cy=\"13.5\" r=\"3.5\"/>",
        ["alert"] = "<path d=\"M12 4l9 15.5H3z\"/><path d=\"M12 10v4M12 17h.01\"/>",
        ["check"] = "<circle cx=\"12\" cy=\"12\" r=\"9\"/><path d=\"M8 12.5l2.7 2.7L16 9.8\"/>",
        ["eye"] = "<path d=\"M2.5 12S6 5.5 12 5.5 21.5 12 21.5 12 18 18.5 12 18.5 2.5 12 2.5 12z\"/><circle cx=\"12\" cy=\"12\" r=\"3\"/>",
        ["send"] = "<path d=\"M21 3.5L10.5 14M21 3.5l-6.5 17-4-6.5-6.5-4z\"/>",
        ["flag"] = "<path d=\"M5 21V4M5 4.5h11l-2 4 2 4H5\"/>",
        ["ban"] = "<circle cx=\"12\" cy=\"12\" r=\"9\"/><path d=\"M5.6 5.6l12.8 12.8\"/>",
        ["monitor"] = "<rect x=\"3\" y=\"4\" width=\"18\" height=\"12\" rx=\"2\"/><path d=\"M8.5 20h7M12 16v4\"/>",
        ["phone"] = "<rect x=\"6.5\" y=\"2.5\" width=\"11\" height=\"19\" rx=\"2.5\"/><path d=\"M11 18.5h2\"/>",
        ["tablet"] = "<rect x=\"4.5\" y=\"2.5\" width=\"15\" height=\"19\" rx=\"2.5\"/><path d=\"M11 18.5h2\"/>",
        ["bot"] = "<rect x=\"4.5\" y=\"8\" width=\"15\" height=\"11\" rx=\"3\"/><path d=\"M12 8V4.5M9 13h.01M15 13h.01\"/>",
        ["building"] = "<path d=\"M4.5 21V5a1.5 1.5 0 0 1 1.5-1.5h8A1.5 1.5 0 0 1 15.5 5v16M15.5 9.5H18a1.5 1.5 0 0 1 1.5 1.5v10M3 21h18M8 7.5h4M8 11.5h4M8 15.5h4\"/>",
        ["cog"] = "<circle cx=\"12\" cy=\"12\" r=\"3\"/><path d=\"M19.4 15a1.6 1.6 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.6 1.6 0 0 0-2.7 1.1V21a2 2 0 0 1-4 0v-.1a1.6 1.6 0 0 0-2.7-1.1l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.6 1.6 0 0 0-1.1-2.7H3a2 2 0 0 1 0-4h.1a1.6 1.6 0 0 0 1.1-2.7l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.6 1.6 0 0 0 2.7-1.1V3a2 2 0 0 1 4 0v.1a1.6 1.6 0 0 0 2.7 1.1l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.6 1.6 0 0 0 1.1 2.7h.1a2 2 0 0 1 0 4h-.1a1.6 1.6 0 0 0-1.5 1z\"/>",
        ["rocket"] = "<path d=\"M5 15c-1.5 1.5-2 5-2 5s3.5-.5 5-2M14.5 4.5c3-1 5-1 5-1s0 2-1 5L12 15l-3-3z\"/><circle cx=\"15\" cy=\"9\" r=\"1.5\"/>",
        ["chat"] = "<path d=\"M20.5 12a8 8 0 0 1-11.7 7.1L3.5 20.5l1.4-5.3A8 8 0 1 1 20.5 12z\"/>",
        ["bulb"] = "<path d=\"M9 18.5h6M10 21.5h4M12 2.5a6.5 6.5 0 0 0-3.8 11.8c.5.4.8 1 .8 1.7v.5h6V16c0-.7.3-1.3.8-1.7A6.5 6.5 0 0 0 12 2.5z\"/>",
        ["megaphone"] = "<path d=\"M3.5 10v4h3l8 5V5l-8 5zM18 9a4 4 0 0 1 0 6\"/>",
        ["hourglass"] = "<path d=\"M6.5 3h11M6.5 21h11M7.5 3c0 5 9 5 9 9s-9 4-9 9M16.5 3c0 5-9 5-9 9\"/>",
        ["download"] = "<path d=\"M12 4v11M7.5 10.5L12 15l4.5-4.5\"/><path d=\"M3.5 14.5v3.5a2.5 2.5 0 0 0 2.5 2.5h12a2.5 2.5 0 0 0 2.5-2.5v-3.5\"/>",
    };

    public static string Raw(string name, int size = 18, string cls = "ni") =>
        $"<svg class=\"{cls}\" width=\"{size}\" height=\"{size}\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.7\" stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\">{Paths[name]}</svg>";

    public static Microsoft.AspNetCore.Html.HtmlString Svg(string name, int size = 18, string cls = "ni") => new(Raw(name, size, cls));
}
