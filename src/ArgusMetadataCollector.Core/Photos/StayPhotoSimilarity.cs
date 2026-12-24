using SkiaSharp;

namespace RMTecnologia.ArgusMetadataCollector.Core.Photos;

/// <summary>Região da vaga na foto, em frações de 0 a 1 da largura e da altura.</summary>
public sealed record PhotoRegion(double X, double Y, double Width, double Height)
{
    /// <summary>Região da D05 do coletor de teste (faixa amarela), usada enquanto a doca não tem região desenhada.</summary>
    public static readonly PhotoRegion Default = new(0.48, 0.19, 0.27, 0.73);

    public static PhotoRegion? From(double? x, double? y, double? width, double? height) =>
        x is { } a && y is { } b && width is { } w && height is { } h && w > 0.02 && h > 0.02 ? new PhotoRegion(a, b, w, h).Clamp() : null;

    public PhotoRegion Clamp()
    {
        var x = Math.Clamp(X, 0, 0.98);
        var y = Math.Clamp(Y, 0, 0.98);
        return new PhotoRegion(x, y, Math.Clamp(Width, 0.02, 1 - x), Math.Clamp(Height, 0.02, 1 - y));
    }
}

/// <summary>
/// Semelhança entre duas fotos da mesma vaga, de 0 (nada parecido) a 1 (igual), dentro da região da vaga. Junta duas medidas:
/// <list type="bullet">
/// <item><b>Forma</b> (70%): a região em tons de cinza, reduzida a 24 × 40 pontos e comparada ponto a ponto (correlação). Distingue
/// cabine, baú e logotipos, inclusive entre caminhões da mesma cor.</item>
/// <item><b>Cor</b> (30%): histograma HSV de duas partes da região (o teto, parte de cima, quase nunca tapada, e a cabine, parte de baixo).
/// Pixels com pouca saturação (branco, cinza, preto) contam como neutros, porque neles a matiz é só ruído.</item>
/// </list>
/// Calibrado com as fotos reais da D05 de 21-22/12/2026: mesmo caminhão de 0,71 a 0,99; caminhões diferentes ou doca vazia de 0,28 a 0,65.
/// </summary>
public static class StayPhotoSimilarity
{
    private const int HueBins = 18, SatBins = 4, ValBins = 4;
    private const int GridWidth = 24, GridHeight = 40;
    private const double ShapeWeight = 0.7;

    /// <summary>Nota entre duas fotos JPEG; nula se alguma não puder ser lida.</summary>
    public static double? Score(byte[] first, byte[] second, PhotoRegion region)
    {
        using var a = Decode(first);
        using var b = Decode(second);
        if (a is null || b is null)
            return null;
        var r = region.Clamp();
        return ShapeWeight * Shape(a, b, r) + (1 - ShapeWeight) * Color(a, b, r);
    }

    /// <summary>Só a semelhança de cor entre duas fotos JPEG; nula se alguma não puder ser lida.</summary>
    public static double? ColorScore(byte[] first, byte[] second, PhotoRegion region)
    {
        using var a = Decode(first);
        using var b = Decode(second);
        return a is null || b is null ? null : Color(a, b, region.Clamp());
    }

    /// <summary>Recorte da vaga, com uma margem de 5% da foto, em JPEG; nulo se a foto não puder ser lida.</summary>
    public static byte[]? Crop(byte[] photo, PhotoRegion region)
    {
        using var bitmap = Decode(photo);
        if (bitmap is null)
            return null;
        const double Margin = 0.05;
        var r = region.Clamp();
        var area = new SKRectI(
            (int)(Math.Max(0, r.X - Margin) * bitmap.Width), (int)(Math.Max(0, r.Y - Margin) * bitmap.Height),
            (int)(Math.Min(1, r.X + r.Width + Margin) * bitmap.Width), (int)(Math.Min(1, r.Y + r.Height + Margin) * bitmap.Height));
        using var image = SKImage.FromBitmap(bitmap);
        using var part = image.Subset(area);
        using var data = part?.Encode(SKEncodedImageFormat.Jpeg, 85);
        return data?.ToArray();
    }

    /// <summary>Lê a foto; nulo se não for uma imagem válida (o leitor pode lançar exceção com dados corrompidos).</summary>
    private static SKBitmap? Decode(byte[] data)
    {
        if (data is not { Length: > 16 })
            return null;
        try
        {
            return SKBitmap.Decode(data);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NullReferenceException)
        {
            return null;
        }
    }

    /// <summary>Correlação dos tons de cinza da região reduzida, de 0 a 1 (negativa conta como 0).</summary>
    internal static double Shape(SKBitmap a, SKBitmap b, PhotoRegion region)
    {
        var ga = Grid(a, region);
        var gb = Grid(b, region);
        double sum = 0;
        for (var i = 0; i < ga.Length; i++)
            sum += ga[i] * gb[i];
        return Math.Clamp(sum, 0, 1);
    }

    /// <summary>Região em tons de cinza, reduzida pela média de cada bloco, com média zero e norma 1.</summary>
    internal static double[] Grid(SKBitmap bitmap, PhotoRegion region)
    {
        var x0 = region.X * bitmap.Width;
        var y0 = region.Y * bitmap.Height;
        var cw = region.Width * bitmap.Width / GridWidth;
        var ch = region.Height * bitmap.Height / GridHeight;
        var grid = new double[GridWidth * GridHeight];
        for (var gy = 0; gy < GridHeight; gy++)
            for (var gx = 0; gx < GridWidth; gx++)
            {
                int xa = (int)(x0 + gx * cw), xb = Math.Max(xa + 1, (int)(x0 + (gx + 1) * cw));
                int ya = (int)(y0 + gy * ch), yb = Math.Max(ya + 1, (int)(y0 + (gy + 1) * ch));
                double sum = 0;
                var n = 0;
                for (var y = ya; y < Math.Min(yb, bitmap.Height); y++)
                    for (var x = xa; x < Math.Min(xb, bitmap.Width); x++)
                    {
                        var c = bitmap.GetPixel(x, y);
                        sum += 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;
                        n++;
                    }
                grid[gy * GridWidth + gx] = n == 0 ? 0 : sum / n;
            }
        var mean = grid.Average();
        double norm = 0;
        for (var i = 0; i < grid.Length; i++)
        {
            grid[i] -= mean;
            norm += grid[i] * grid[i];
        }
        norm = Math.Sqrt(norm);
        if (norm > 0)
            for (var i = 0; i < grid.Length; i++)
                grid[i] /= norm;
        return grid;
    }

    /// <summary>Média da interseção dos histogramas do teto (55% de cima) e da cabine (60% de baixo).</summary>
    internal static double Color(SKBitmap a, SKBitmap b, PhotoRegion r)
    {
        var roof = new PhotoRegion(r.X, r.Y, r.Width, r.Height * 0.55);
        var cab = new PhotoRegion(r.X, r.Y + r.Height * 0.40, r.Width, r.Height * 0.60);
        return (Intersection(Histogram(a, roof), Histogram(b, roof)) + Intersection(Histogram(a, cab), Histogram(b, cab))) / 2;
    }

    internal static double[] Histogram(SKBitmap bitmap, PhotoRegion region)
    {
        var bins = new double[HueBins * SatBins * ValBins];
        var x0 = (int)(region.X * bitmap.Width);
        var y0 = (int)(region.Y * bitmap.Height);
        var x1 = Math.Min(bitmap.Width, (int)((region.X + region.Width) * bitmap.Width));
        var y1 = Math.Min(bitmap.Height, (int)((region.Y + region.Height) * bitmap.Height));
        // Em 1280 × 720, um pixel a cada 2: basta para o histograma e reduz o tempo em 4 vezes.
        var step = Math.Max(1, Math.Min(bitmap.Width, bitmap.Height) / 360);
        double total = 0;
        for (var y = y0; y < y1; y += step)
            for (var x = x0; x < x1; x += step)
            {
                bitmap.GetPixel(x, y).ToHsv(out var h, out var s, out var v);
                var hb = s < 15 ? 0 : Math.Min(HueBins - 1, (int)(h / (360f / HueBins)));
                var sb = Math.Min(SatBins - 1, (int)(s / (100f / SatBins)));
                var vb = Math.Min(ValBins - 1, (int)(v / (100f / ValBins)));
                bins[(hb * SatBins + sb) * ValBins + vb]++;
                total++;
            }
        if (total > 0)
            for (var i = 0; i < bins.Length; i++)
                bins[i] /= total;
        return bins;
    }

    internal static double Intersection(double[] a, double[] b)
    {
        double sum = 0;
        for (var i = 0; i < a.Length; i++)
            sum += Math.Min(a[i], b[i]);
        return sum;
    }
}
