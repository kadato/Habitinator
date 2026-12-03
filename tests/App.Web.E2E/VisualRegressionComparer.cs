using SkiaSharp;

using Xunit.Sdk;

namespace App.Web.E2E;

/// <summary>
///     Compares screenshots against committed baselines. The tolerances cover antialiasing
///     and one-pixel rasterization shifts, not layout changes.
/// </summary>
internal static class VisualRegressionComparer
{
    private const int ChannelTolerance = 12;

    // One-pixel shifts are handled per pixel below, so this budget only has to absorb
    // antialiasing. At 0.1% it still catches a missing label or icon on a phone viewport.
    private const double MaxMismatchRatio = 0.001;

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
        var width = expected.Width;
        var height = expected.Height;
        var diffPixels = new SKColor[expectedPixels.Length];
        var mismatches = 0;

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = (y * width) + x;
                var after = actualPixels[index];
                if (!IsWithinJitter(expectedPixels, width, height, x, y, after))
                {
                    mismatches++;
                    diffPixels[index] = SKColors.Magenta;
                }
                else
                {
                    diffPixels[index] = after.WithAlpha(96);
                }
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
            $"({ratio:P2}). Diff written to {diffPath}. " +
            "If the change is intended, rerun with E2E_UPDATE_VISUAL_BASELINES=1 " +
            "and commit the refreshed PNG with the UI change.");
    }

    /// <summary>
    ///     Accepts an actual pixel that matches the baseline pixel or one of its four
    ///     neighbors. Containment, subpixel rounding, and antialiasing move an edge by a
    ///     row or column without changing the layout, and a removed or recolored element
    ///     still differs from every neighbor.
    /// </summary>
    private static bool IsWithinJitter(SKColor[] expected, int width, int height, int x, int y, SKColor actual)
    {
        var index = (y * width) + x;
        if (Matches(expected[index], actual))
        {
            return true;
        }

        if (x > 0 && Matches(expected[index - 1], actual))
        {
            return true;
        }

        if (x < width - 1 && Matches(expected[index + 1], actual))
        {
            return true;
        }

        if (y > 0 && Matches(expected[index - width], actual))
        {
            return true;
        }

        return y < height - 1 && Matches(expected[index + width], actual);
    }

    private static bool Matches(SKColor expected, SKColor actual) =>
        Math.Abs(expected.Red - actual.Red) <= ChannelTolerance
        && Math.Abs(expected.Green - actual.Green) <= ChannelTolerance
        && Math.Abs(expected.Blue - actual.Blue) <= ChannelTolerance
        && Math.Abs(expected.Alpha - actual.Alpha) <= ChannelTolerance;
}
