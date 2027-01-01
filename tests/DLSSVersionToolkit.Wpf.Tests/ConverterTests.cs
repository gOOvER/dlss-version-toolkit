using System.Globalization;
using System.Windows;
using DLSSVersionToolkit.Converters;
using DLSSVersionToolkit.Core.Models;

namespace DLSSVersionToolkit.Wpf.Tests;

public class ConverterTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void InverseBoolConverter_InvertsBooleans(bool input, bool expected)
    {
        var conv = new InverseBoolConverter();
        Assert.Equal(expected, conv.Convert(input, typeof(bool), null!, CultureInfo.InvariantCulture));
        Assert.Equal(expected, conv.ConvertBack(input, typeof(bool), null!, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void InverseBoolConverter_PassesThroughNonBool()
    {
        var conv = new InverseBoolConverter();
        Assert.Equal("text", conv.Convert("text", typeof(bool), null!, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(true, Visibility.Visible)]
    [InlineData(false, Visibility.Collapsed)]
    public void BoolToVisibilityConverter_MapsVisibility(bool input, Visibility expected)
    {
        var conv = new BoolToVisibilityConverter();
        Assert.Equal(expected, conv.Convert(input, typeof(Visibility), null!, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void BoolToVisibilityConverter_NonBoolReturnsCollapsed()
    {
        var conv = new BoolToVisibilityConverter();
        Assert.Equal(Visibility.Collapsed, conv.Convert("not-a-bool", typeof(Visibility), null!, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void DlssPresetDescriptionConverter_FormatsSrRrAndFgModes()
    {
        var sr = new DlssPresetDescriptionConverter();
        var rr = new DlssPresetDescriptionConverter { Mode = "Rr" };
        var fg = new DlssPresetDescriptionConverter { Mode = "Fg" };

        Assert.Equal(DlssPresetDisplay.GetDescription(DlssPreset.K),
            sr.Convert(DlssPreset.K, typeof(string), null!, CultureInfo.InvariantCulture));
        Assert.Equal(DlssPresetDisplay.GetRrDescription(DlssPreset.F),
            rr.Convert(DlssPreset.F, typeof(string), null!, CultureInfo.InvariantCulture));
        Assert.Equal(DlssPresetDisplay.GetFgDescription(DlssPreset.B),
            fg.Convert(DlssPreset.B, typeof(string), null!, CultureInfo.InvariantCulture));
        Assert.Equal("fallback", sr.Convert("fallback", typeof(string), null!, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(DlssgMode.Disabled, "Don't change")]
    [InlineData(DlssgMode.Off, "Off")]
    [InlineData(DlssgMode.On, "Fixed")]
    [InlineData(DlssgMode.Auto, "Auto")]
    [InlineData(DlssgMode.Dynamic, "Dynamic")]
    public void DlssgModeLabelConverter_ReturnsHumanReadableLabels(DlssgMode mode, string expected)
    {
        var conv = new DlssgModeLabelConverter();
        Assert.Equal(expected, conv.Convert(mode, typeof(string), null!, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(2, "2x")]
    [InlineData(4, "4x")]
    [InlineData(6, "6x")]
    public void FrameGenMultiplierLabelConverter_FormatsMultiplier(int mult, string expected)
    {
        var conv = new FrameGenMultiplierLabelConverter();
        Assert.Equal(expected, conv.Convert(mult, typeof(string), null!, CultureInfo.InvariantCulture));
    }
}
