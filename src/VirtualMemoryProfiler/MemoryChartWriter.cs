using System.Globalization;
using System.Text;

namespace VirtualMemoryProfiler;

/// <summary>Создаёт автономный SVG-график Working Set и Private по замерам.</summary>
internal static class MemoryChartWriter
{
    private const int Width = 1100;
    private const int Height = 650;
    private const int Left = 105;
    private const int Right = 1040;
    private const int Top = 90;
    private const int Bottom = 500;

    public static void Write(string path, IReadOnlyList<MemorySample> samples)
    {
        if (samples.Count == 0) return;

        double[] seconds = samples
            .Select(s => (s.TimestampUtc - samples[0].TimestampUtc).TotalSeconds)
            .ToArray();
        double duration = Math.Max(seconds[^1], 1);
        double maxMiB = samples.Max(s => Math.Max(s.WorkingSetBytes, s.PrivateBytes)) / 1024d / 1024d;
        double yMax = Math.Max(10, Math.Ceiling(maxMiB / 50) * 50);

        double X(double value) => Left + value / duration * (Right - Left);
        double Y(double value) => Bottom - value / yMax * (Bottom - Top);
        string N(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

        var svg = new StringBuilder();
        svg.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{Width}\" height=\"{Height}\" viewBox=\"0 0 {Width} {Height}\">");
        svg.AppendLine("<rect width=\"100%\" height=\"100%\" fill=\"white\"/>");
        svg.AppendLine("<g font-family=\"Segoe UI, Arial, sans-serif\" fill=\"#172033\">");
        svg.AppendLine("<text x=\"550\" y=\"38\" text-anchor=\"middle\" font-size=\"24\" font-weight=\"600\">Потребление памяти процесса</text>");
        svg.AppendLine("<text x=\"28\" y=\"290\" text-anchor=\"middle\" font-size=\"16\" transform=\"rotate(-90 28 290)\">Память, МиБ</text>");
        svg.AppendLine($"<text x=\"{(Left + Right) / 2}\" y=\"590\" text-anchor=\"middle\" font-size=\"16\">Время от первого замера, с</text>");

        const int yTicks = 5;
        for (int i = 0; i <= yTicks; i++)
        {
            double value = yMax * i / yTicks;
            double y = Y(value);
            svg.AppendLine($"<line x1=\"{Left}\" y1=\"{N(y)}\" x2=\"{Right}\" y2=\"{N(y)}\" stroke=\"#d9e0ea\"/>");
            svg.AppendLine($"<text x=\"{Left - 12}\" y=\"{N(y + 5)}\" text-anchor=\"end\" font-size=\"13\">{N(value)}</text>");
        }

        const int xTicks = 4;
        for (int i = 0; i <= xTicks; i++)
        {
            double value = duration * i / xTicks;
            double x = X(value);
            svg.AppendLine($"<line x1=\"{N(x)}\" y1=\"{Top}\" x2=\"{N(x)}\" y2=\"{Bottom}\" stroke=\"#eef1f5\"/>");
            svg.AppendLine($"<text x=\"{N(x)}\" y=\"{Bottom + 24}\" text-anchor=\"middle\" font-size=\"13\">{N(value)}</text>");
        }

        svg.AppendLine($"<line x1=\"{Left}\" y1=\"{Bottom}\" x2=\"{Right}\" y2=\"{Bottom}\" stroke=\"#586174\"/>");
        svg.AppendLine($"<line x1=\"{Left}\" y1=\"{Top}\" x2=\"{Left}\" y2=\"{Bottom}\" stroke=\"#586174\"/>");

        AddSeries(svg, samples, seconds, X, Y, s => s.WorkingSetBytes, "#2563eb");
        AddSeries(svg, samples, seconds, X, Y, s => s.PrivateBytes, "#16a34a");

        svg.AppendLine("<line x1=\"420\" y1=\"550\" x2=\"455\" y2=\"550\" stroke=\"#2563eb\" stroke-width=\"4\"/><text x=\"463\" y=\"555\" font-size=\"15\">Working Set</text>");
        svg.AppendLine("<line x1=\"620\" y1=\"550\" x2=\"655\" y2=\"550\" stroke=\"#16a34a\" stroke-width=\"4\"/><text x=\"663\" y=\"555\" font-size=\"15\">Private</text>");
        svg.AppendLine("</g></svg>");

        File.WriteAllText(path, svg.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void AddSeries(
        StringBuilder svg,
        IReadOnlyList<MemorySample> samples,
        IReadOnlyList<double> seconds,
        Func<double, double> x,
        Func<double, double> y,
        Func<MemorySample, long> selector,
        string color)
    {
        string points = string.Join(" ", samples.Select((sample, index) =>
            $"{x(seconds[index]).ToString("0.##", CultureInfo.InvariantCulture)},{y(selector(sample) / 1024d / 1024d).ToString("0.##", CultureInfo.InvariantCulture)}"));
        svg.AppendLine($"<polyline points=\"{points}\" fill=\"none\" stroke=\"{color}\" stroke-width=\"3\" stroke-linejoin=\"round\" stroke-linecap=\"round\"/>");

        for (int i = 0; i < samples.Count; i++)
        {
            double value = selector(samples[i]) / 1024d / 1024d;
            svg.AppendLine($"<circle cx=\"{x(seconds[i]).ToString("0.##", CultureInfo.InvariantCulture)}\" cy=\"{y(value).ToString("0.##", CultureInfo.InvariantCulture)}\" r=\"4\" fill=\"{color}\"/>");
        }
    }
}
