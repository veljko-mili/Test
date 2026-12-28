using Docnet.Core;
using Docnet.Core.Models;

namespace Fm.Drawings;

/// <summary>Reads floor plans from PDF files. A page becomes a picture with a see-through background.</summary>
public static class PdfPlan
{
    /// <summary>The longer side of the picture of a plan, in pixels.</summary>
    public const int PlanPixels = 5000;
    private const double MillimetresPerPoint = 25.4 / 72;
    /// <summary>The PDF library can do one thing at a time.</summary>
    private static readonly object Gate = new();

    public static bool IsPdf(string path) => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    public static int PageCount(string path)
    {
        var bytes = File.ReadAllBytes(path);
        lock (Gate)
            return Guarded(() =>
            {
                using var doc = DocLib.Instance.GetDocReader(bytes, new PageDimensions(1.0));
                return doc.GetPageCount();
            });
    }

    /// <summary>A page as a plan: units are millimetres of paper, so its size in the building comes from the alignment.</summary>
    public static Drawing2D Read(string path, int page, int maxPixels = PlanPixels)
    {
        var (image, width, height) = Render(File.ReadAllBytes(path), page, maxPixels);
        ClearPaper(image.Bgra);
        return Drawing2D.FromImage(image, width, height);
    }

    /// <summary>Small pictures of all pages on white paper, to choose from.</summary>
    public static IEnumerable<PlanImage> Previews(string path, int maxPixels = 260)
    {
        var bytes = File.ReadAllBytes(path);
        for (int i = 0, n = PageCount(path); i < n; i++)
        {
            var (image, _, _) = Render(bytes, i, maxPixels);
            OnWhite(image.Bgra);
            yield return image;
        }
    }

    private static (PlanImage Image, double Width, double Height) Render(byte[] file, int page, int maxPixels)
    {
        lock (Gate)
            return Guarded(() =>
            {
                int w, h;
                using (var doc = DocLib.Instance.GetDocReader(file, new PageDimensions(10.0))) // tenths of a point
                {
                    if (page < 0 || page >= doc.GetPageCount()) throw new InvalidDataException("The PDF does not have this page.");
                    using var size = doc.GetPageReader(page);
                    (w, h) = (size.GetPageWidth(), size.GetPageHeight());
                }
                if (w <= 0 || h <= 0) throw new InvalidDataException("The page of the PDF is empty.");
                using var scaled = DocLib.Instance.GetDocReader(file, new PageDimensions(maxPixels * 10.0 / Math.Max(w, h)));
                using var reader = scaled.GetPageReader(page);
                var pixels = reader.GetImage(RenderFlags.RenderAnnotations);
                return (new PlanImage(reader.GetPageWidth(), reader.GetPageHeight(), pixels), w / 10.0 * MillimetresPerPoint, h / 10.0 * MillimetresPerPoint);
            });
    }

    private static T Guarded<T>(Func<T> read)
    {
        try { return read(); }
        catch (InvalidDataException) { throw; }
        catch (Exception ex) { throw new InvalidDataException("The PDF cannot be read. It may be damaged or protected with a password.", ex); }
    }

    /// <summary>
    /// White paper becomes see-through and lines keep their colour: every pixel gets the lowest opacity that gives
    /// the same colour on white. So the model shows under the plan, also when the PDF paints its own white background.
    /// </summary>
    internal static void ClearPaper(byte[] p)
    {
        OnWhite(p);
        for (int i = 0; i + 3 < p.Length; i += 4)
        {
            int a = 255 - Math.Min(p[i], Math.Min(p[i + 1], p[i + 2]));
            if (a < 6) { p[i] = p[i + 1] = p[i + 2] = p[i + 3] = 0; continue; } // nearly white (scans)
            for (int k = 0; k < 3; k++) p[i + k] = (byte)Math.Clamp(((p[i + k] - (255 - a)) * 255 + a / 2) / a, 0, 255);
            p[i + 3] = (byte)a;
        }
    }

    /// <summary>What is see-through in the picture gets white paper behind it.</summary>
    internal static void OnWhite(byte[] p)
    {
        for (int i = 0; i + 3 < p.Length; i += 4)
        {
            int a = p[i + 3];
            if (a == 255) continue;
            for (int k = 0; k < 3; k++) p[i + k] = (byte)((p[i + k] * a + 255 * (255 - a) + 127) / 255);
            p[i + 3] = 255;
        }
    }
}
