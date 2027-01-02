using Raylib_cs;

namespace Oses.Shell.Ui;

/// <summary>A game's icon at the two sizes the carousel shows at rest.</summary>
internal readonly record struct CartridgeIcon(Texture2D Large, Texture2D Small)
{
    public const int LargeSize = 160, SmallSize = 104;

    /// <summary>
    /// Some icons have white pixels with alpha 1/255 for a background, which shows as a faint square: they become fully
    /// transparent. The Pi's GPU samples slightly outside a pixel even at 1:1, so transparent pixels next to the outline
    /// take its colour, and clamping keeps the opposite edge of the picture out of the border. Not premultiplied alpha:
    /// a change of the blend mode splits the frame into more GPU jobs, ~6 ms each with MSAA on VideoCore IV.
    /// </summary>
    public static CartridgeIcon? Load(string path)
    {
        Image image = Raylib.LoadImage(path);
        if (image.Width == 0) return null;
        Raylib.ImageFormat(ref image, PixelFormat.UncompressedR8G8B8A8);
        Raylib.ImageAlphaClear(ref image, Color.Blank, 0.02f);
        // Pixel art, also when saved enlarged, keeps whole square pixels; other pictures are resampled smoothly.
        int block = BlockSize(image);
        if (block > 1) Raylib.ImageResizeNN(ref image, image.Width / block, image.Height / block);
        bool pixelArt = block > 1 || Math.Max(image.Width, image.Height) <= 48;
        var icon = new CartridgeIcon(Fit(image, LargeSize, pixelArt), Fit(image, SmallSize, pixelArt));
        Raylib.UnloadImage(image);
        return icon.Large.Id != 0 && icon.Small.Id != 0 ? icon : null;
    }

    public void Unload()
    {
        Raylib.UnloadTexture(Large);
        Raylib.UnloadTexture(Small);
    }

    private static Texture2D Fit(Image source, int size, bool pixelArt)
    {
        Image image = Raylib.ImageCopy(source);
        int longest = Math.Max(image.Width, image.Height);
        if (pixelArt && longest <= size)
        {
            int k = size / longest;
            Raylib.ImageResizeNN(ref image, image.Width * k, image.Height * k);
        }
        else
        {
            float k = (float)size / longest;
            Raylib.ImageResize(ref image, Math.Max(1, (int)MathF.Round(image.Width * k)), Math.Max(1, (int)MathF.Round(image.Height * k)));
        }
        SpreadOutline(image);
        Texture2D tex = Raylib.LoadTextureFromImage(image);
        Raylib.UnloadImage(image);
        Raylib.SetTextureFilter(tex, TextureFilter.Bilinear);
        Raylib.SetTextureWrap(tex, TextureWrap.Clamp);
        return tex;
    }

    /// <summary>Gives transparent pixels the average colour of their visible neighbours, keeping them transparent.</summary>
    private static unsafe void SpreadOutline(Image image)
    {
        var px = (Color*)image.Data;
        int w = image.Width, h = image.Height;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (px[y * w + x].A != 0) continue;
                int r = 0, g = 0, b = 0, n = 0;
                for (int ny = Math.Max(0, y - 1); ny <= Math.Min(h - 1, y + 1); ny++)
                    for (int nx = Math.Max(0, x - 1); nx <= Math.Min(w - 1, x + 1); nx++)
                    {
                        Color c = px[ny * w + nx];
                        if (c.A == 0) continue;
                        (r, g, b, n) = (r + c.R, g + c.G, b + c.B, n + 1);
                    }
                if (n > 0) px[y * w + x] = new Color((byte)(r / n), (byte)(g / n), (byte)(b / n), (byte)0);
            }
    }

    /// <summary>The largest k for which the picture consists of one-coloured k×k blocks.</summary>
    private static unsafe int BlockSize(Image image)
    {
        var px = (uint*)image.Data;
        int w = image.Width, h = image.Height;
        for (int k = Math.Min(w, h) / 8; k > 1; k--)
            if (w % k == 0 && h % k == 0 && IsBlocky(px, w, h, k)) return k;
        return 1;
    }

    private static unsafe bool IsBlocky(uint* px, int w, int h, int k)
    {
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (px[y * w + x] != px[(y - y % k) * w + x - x % k]) return false;
        return true;
    }
}

/// <summary>What is on the label.</summary>
/// <param name="IsApp">A memory card instead of a cartridge.</param>
/// <param name="Strip">Text at the bottom of the label.</param>
/// <param name="Update">There is an update: the strip turns green and gets an arrow.</param>
/// <param name="IsFiles">The built-in file manager: a folder on the whole label, no strip.</param>
internal readonly record struct CartridgeLook(string Id, string Name, bool IsApp = false, CartridgeIcon? Icon = null,
    string Strip = "", bool Update = false, bool IsFiles = false);

/// <summary>A game cartridge or an application's card standing in the slot.</summary>
internal static class Cartridge
{
    public const float SelectedWidth = 232, NeighbourWidth = 192;
    private const float ShoulderY = 40, LabelX = 18, LabelY = 46, StripHeight = 34;
    /// <summary>A cartridge reaches this far below the given bottom line.</summary>
    public const float BelowBottom = 12;

    /// <param name="cx">Centre of the cartridge.</param>
    /// <param name="bottom">Everything below this line is hidden by the console's body.</param>
    /// <param name="focus">1 — the selected one, 0 — a neighbour, between them while the carousel moves.</param>
    public static void Draw(float cx, float y, float bottom, float focus, in CartridgeLook look)
    {
        (string id, string name, _, CartridgeIcon? icon, string strip, bool update, _) = look;
        float w = MathF.Round(NeighbourWidth + (SelectedWidth - NeighbourWidth) * focus);
        float iconSize = CartridgeIcon.SmallSize + (CartridgeIcon.LargeSize - CartridgeIcon.SmallSize) * focus;
        float light = 0.82f + 0.18f * focus;
        Color Lit(Color c) => Palette.Scale(c, light);

        Color plastic = Lit(Theme.Palette.Plastic);
        Color edge = Lit(Palette.Mix(Theme.Palette.Plastic, Color.White, 0.12f));
        Color dark = Lit(Palette.Scale(Theme.Palette.Plastic, 0.6f));
        float x = MathF.Round(cx - w / 2);
        y = MathF.Round(y);
        float h = bottom - y + BelowBottom;

        if (look.IsApp)
        {
            float cut = MathF.Round(w * 0.16f);
            CutRectangle(new Rectangle(x, y, w, h), 6, cut, edge);
            CutRectangle(new Rectangle(x + 3, y + 4, w - 3, h - 4), 3, cut + 1, plastic);
            Ui.Draw.Panel(new Rectangle(x + 20, y + 16, 76, 12), 6, dark);
        }
        else
        {
            // Shoulders, then the narrower top with cut corners.
            Ui.Draw.Panel(new Rectangle(x, y + ShoulderY, w, h - ShoulderY), 6, edge);
            Ui.Draw.Panel(new Rectangle(x + 3, y + ShoulderY + 2, w - 3, h - ShoulderY), 6, plastic);
            Raylib.DrawTriangleStrip([new(x + 16, y), new(x + 10, y + 6), new(x + w - 16, y), new(x + w - 10, y + 6)], 4, edge);
            Raylib.DrawRectangleRec(new Rectangle(x + 10, y + 6, w - 20, ShoulderY), plastic);
            for (int i = 0; i < 8; i++)
                Ui.Draw.Panel(new Rectangle(x + MathF.Round(w / 2) - 46 + i * 12, y + 12, 6, 16), 2, dark);
        }

        // Label.
        var label = new Rectangle(x + LabelX, y + LabelY, w - 2 * LabelX, MathF.Round(iconSize) + 22 + StripHeight);
        Ui.Draw.Panel(new Rectangle(label.X - 3, label.Y - 3, label.Width + 6, label.Height + 6), 9, dark);
        if (look.IsFiles)
        {
            Ui.Draw.Panel(label, 7, Lit(Theme.Accent));
            // A neighbour's label ends behind the body: the folder stands higher there.
            Icons.Folder(label.X + label.Width / 2, label.Y + (label.Height - StripHeight * (1 - focus)) / 2, MathF.Round(84 + 44 * focus), Lit(Theme.OnAccent));
            return;
        }
        Color stripFill = Lit(update ? Theme.UpdateFill : PaperColor), stripText = Lit(update ? Theme.OnDanger : PaperInk);
        Ui.Draw.Panel(label, 7, stripFill);
        var picture = new Rectangle(label.X, label.Y, label.Width, label.Height - StripHeight);
        Ui.Draw.Panel(picture, 7, Lit(Theme.LabelColor(id)));
        Raylib.DrawRectangleRec(new Rectangle(picture.X, picture.Y + 10, picture.Width, picture.Height - 10), Lit(Theme.LabelColor(id)));

        if (icon is { } ic)
        {
            // The ready sizes are drawn 1:1; while moving the large one is scaled.
            Texture2D tex = focus <= 0 ? ic.Small : ic.Large;
            float k = focus <= 0 ? 1 : iconSize / CartridgeIcon.LargeSize;
            float iw = MathF.Round(tex.Width * k), ih = MathF.Round(tex.Height * k);
            var at = new Rectangle(MathF.Round(picture.X + (picture.Width - iw) / 2), MathF.Round(picture.Y + (picture.Height - ih) / 2), iw, ih);
            var tint = Palette.Scale(Color.White, light);
            Raylib.DrawTexturePro(tex, new Rectangle(0, 0, tex.Width, tex.Height), at, default, 0, tint);
        }
        else
        {
            string letter = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?";
            Ui.Draw.TextCentered(Fonts.Big, letter, picture, Lit(Theme.OnDanger));
        }

        var stripRect = new Rectangle(label.X + 8, label.Y + label.Height - StripHeight, label.Width - 16, StripHeight);
        if (update)
        {
            string text = Ui.Draw.Ellipsize(Fonts.SmallBold, strip, stripRect.Width - 24);
            float tw = Ui.Draw.Width(Fonts.SmallBold, text) + 24;
            float tx = stripRect.X + (stripRect.Width - tw) / 2;
            Icons.Draw(Icon.ArrowUp, tx + 10, stripRect.Y + StripHeight / 2, stripText);
            Ui.Draw.TextMid(Fonts.SmallBold, text, tx + 24, stripRect.Y + StripHeight / 2, stripText);
            if (focus < 1) // the strip of a neighbour is behind the body
            {
                Raylib.DrawCircleSector(new(label.X + label.Width - 18, label.Y + 18), 13, 0, 360, 32, stripFill);
                Icons.Draw(Icon.ArrowUp, label.X + label.Width - 18, label.Y + 18, stripText);
            }
        }
        else
        {
            Ui.Draw.TextCentered(Fonts.SmallBold, strip, stripRect, stripText);
        }
    }

    /// <summary>A rectangle with its upper corners cut off; <paramref name="left"/> is not larger than <paramref name="right"/>.</summary>
    private static void CutRectangle(Rectangle r, float left, float right, Color c)
    {
        float end = r.X + r.Width;
        Raylib.DrawRectangleRec(new Rectangle(r.X + left, r.Y, r.Width - left - right, left), c);
        Raylib.DrawRectangleRec(new Rectangle(r.X, r.Y + left, r.Width - right, right - left), c);
        Raylib.DrawRectangleRec(new Rectangle(r.X, r.Y + right, r.Width, r.Height - right), c);
        Raylib.DrawTriangle(new(r.X, r.Y + left), new(r.X + left, r.Y + left), new(r.X + left, r.Y), c);
        Raylib.DrawTriangle(new(end - right, r.Y + right), new(end, r.Y + right), new(end - right, r.Y), c);
    }

    // The label is printed paper: the same in every palette.
    private static readonly Color PaperColor = new(255, 246, 223, 255);
    private static readonly Color PaperInk = new(29, 26, 20, 255);
}
