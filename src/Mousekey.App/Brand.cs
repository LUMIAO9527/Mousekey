using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace Mousekey.App;

internal static class Brand
{
    public const string Name = "Mousekey";
    public const string Tagline = "按住左键，让想法成文。";

    private static readonly Bitmap Logo = LoadLogo();

    private static Bitmap LoadLogo()
    {
        using var stream = typeof(Brand).Assembly.GetManifestResourceStream("Mousekey.Brand.png")
            ?? throw new InvalidOperationException("Missing Mousekey icon resource.");
        return new Bitmap(stream);
    }

    public static Control Mark(double size = 48) =>
        new Image { Width = size, Height = size, Source = Logo };

    public static WindowIcon Icon() => new(Logo);
}
