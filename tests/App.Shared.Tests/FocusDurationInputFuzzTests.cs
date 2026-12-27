using App.Shared.RCL.Services;

using FsCheck.Xunit;

namespace App.Shared.Tests;

public sealed class FocusDurationInputFuzzTests
{
    [Property]
    public void TryParse_NeverThrows(string? input)
    {
        var exception = Xunit.Record.Exception(() => FocusDurationInput.TryParse(input, out _));
        Assert.Null(exception);
    }

    [Property]
    public void Roundtrip_ValidTimeSpans(int hoursVal, int minutesVal, int secondsVal)
    {
        var h = Math.Abs(hoursVal) % 24;
        var m = Math.Abs(minutesVal) % 60;
        var s = Math.Abs(secondsVal) % 60;

        if (h == 0 && m == 0 && s == 0)
        {
            return; // Ignore zero TimeSpan as it is invalid to parse
        }

        var ts = new TimeSpan(h, m, s);

        var formatted = FocusDurationInput.FormatForField(ts);
        Assert.False(string.IsNullOrWhiteSpace(formatted));

        var parsedSuccess = FocusDurationInput.TryParse(formatted, out var parsed);

        Assert.True(parsedSuccess);
        Assert.NotNull(parsed);
        Assert.Equal(ts, parsed.Value);
    }

    [Property]
    public void FormatForField_Clamping_Invariants(TimeSpan ts)
    {
        var formatted = FocusDurationInput.FormatForField(ts);

        if (ts.TotalSeconds <= 0)
        {
            Assert.Equal(string.Empty, formatted);
        }
        else
        {
            var parsedSuccess = FocusDurationInput.TryParse(formatted, out var parsed);
            Assert.True(parsedSuccess);
            Assert.NotNull(parsed);

            var expected = ts > FocusDurationInput.MaxFocusDuration ? FocusDurationInput.MaxFocusDuration : ts;
            // Since FormatForField/TryParse deals with whole seconds:
            Assert.Equal(TimeSpan.FromSeconds((int)expected.TotalSeconds), parsed.Value);
        }
    }
}
