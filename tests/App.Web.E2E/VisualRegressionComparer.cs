using SkiaSharp;

using Xunit.Sdk;

namespace App.Web.E2E;

/// <summary>Compares screenshots against committed baselines with a small tolerance for antialiasing.</summary>
internal static class VisualRegressionComparer
{
    private const int ChannelTolerance = 12;
    private const double MaxMismatchRatio = 0.002;

    public static void AssertMatches(string name, string theme, byte[] actualBytes)
    {
        var baselinePath = Path.Combine(VisualRegressionE2ETests.BaselineDirectory, $"{name}-{theme}.png");
        var update = string.Equals(
            Environment.GetEnvironmentVariable("E2E_UPDATE_VISUAL_BASELINES"),
            "1",
            StringComparison.Ordinal);

        if (update)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(baselinePath)!);
            File.WriteAllBytes(baselinePath, actualBytes);
            return;
        }

        if (!File.Exists(baselinePath))
        {
            throw new XunitException(
                $"Visual baseline '{baselinePath}' is missing. Run the test with E2E_UPDATE_VISUAL_BASELINES=1.");
        }

        using var expected = SKBitmap.Decode(File.ReadAllBytes(baselinePath));
        using var actual = SKBitmap.Decode(actualBytes);
        if (expected is null || actual is null)
        {
            throw new XunitException($"Visual comparison '{name}-{theme}' could not decode a PNG.");
        }

        if (expected.Width != actual.Width || expected.Height != actual.Height)
        {
            throw new XunitException(
                $"Visual comparison '{name}-{theme}' size mismatch: expected {expected.Width}x{expected.Height}, " +
                $"actual {actual.Width}x{actual.Height}.");
        }

        var expectedPixels = expected.Pixels;
        var actualPixels = actual.Pixels;
        var diffPixels = new SKColor[expectedPixels.Length];
        var mismatches = 0;

        for (var i = 0; i < expectedPixels.Length; i++)
        {
            var before = expectedPixels[i];
            var after = actualPixels[i];
            var changed = Math.Abs(before.Red - after.Red) > ChannelTolerance
                || Math.Abs(before.Green - after.Green) > ChannelTolerance
                || Math.Abs(before.Blue - after.Blue) > ChannelTolerance
                || Math.Abs(before.Alpha - after.Alpha) > ChannelTolerance;

            if (changed)
            {
                mismatches++;
                diffPixels[i] = SKColors.Magenta;
            }
            else
            {
                diffPixels[i] = after.WithAlpha(96);
            }
        }

        var ratio = (double)mismatches / expectedPixels.Length;
        if (ratio <= MaxMismatchRatio)
        {
            return;
        }

        var diffDirectory = Path.Combine(Directory.GetCurrentDirectory(), "TestResults", "visual");
        Directory.CreateDirectory(diffDirectory);
        var actualPath = Path.Combine(diffDirectory, $"{name}-{theme}.actual.png");
        File.WriteAllBytes(actualPath, actualBytes);
        var diffPath = Path.Combine(diffDirectory, $"{name}-{theme}.diff.png");
        using (var diff = new SKBitmap(expected.Width, expected.Height))
        {
            diff.Pixels = diffPixels;
            using var image = SKImage.FromBitmap(diff);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(diffPath, data.ToArray());
        }

        throw new XunitException(
            $"Visual comparison '{name}-{theme}' changed in {mismatches} of {expectedPixels.Length} pixels " +
            $"({ratio:P2}). Diff written to {diffPath}.");
    }
}
