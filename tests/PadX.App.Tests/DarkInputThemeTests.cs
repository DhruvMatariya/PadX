using System.Xml.Linq;
using Xunit;

namespace PadX.App.Tests;

public sealed class DarkInputThemeTests
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Theory]
    [InlineData("DashboardView", 2)]
    [InlineData("ZoneEditorView", 6)]
    [InlineData("GesturesView", 14)]
    [InlineData("ApplicationProfilesView", 0)]
    [InlineData("SettingsView", 0)]
    public void PageInputsOptInToDarkTemplates(string page, int minimumInputs)
    {
        var document = Load(page);
        var inputs = document.Descendants().Where(element =>
            element.Name.Namespace == Wpf && element.Name.LocalName is "TextBox" or "ComboBox" or "CheckBox").ToArray();
        Assert.True(inputs.Length >= minimumInputs);
        foreach (var input in inputs)
        {
            var style = (string?)input.Attribute("Style") ?? "";
            if (input.Name == Wpf + "TextBox")
            {
                var reference = style.Replace("{StaticResource ", "").TrimEnd('}');
                if (reference != "DarkTextInput")
                    Assert.Equal("{StaticResource DarkTextInput}", (string?)FindStyle(document, reference).Attribute("BasedOn"));
            }
            else
                Assert.Equal(input.Name == Wpf + "ComboBox"
                    ? "{StaticResource DarkDropDown}" : "{StaticResource DarkCheckBox}", style);
        }
    }

    [Fact]
    public void DarkTemplatesKeepRequiredEditingAndPopupPartsAndStateStyles()
    {
        var theme = Load("Theme");
        var text = FindStyle(theme, "DarkTextInput");
        Assert.Contains(text.Descendants(), element => (string?)element.Attribute(Xaml + "Name") == "PART_ContentHost");
        Assert.Contains(text.Descendants(Wpf + "Trigger"), trigger => (string?)trigger.Attribute("Property") == "IsEnabled");

        var dropdown = FindStyle(theme, "DarkDropDown");
        var popup = Assert.Single(dropdown.Descendants(Wpf + "Popup"));
        Assert.Equal("PART_Popup", (string?)popup.Attribute(Xaml + "Name"));
        Assert.Contains(popup.Descendants(Wpf + "Border"), element => (string?)element.Attribute("Background") == "{StaticResource SurfaceBrush}");
        Assert.Contains(dropdown.Descendants(Wpf + "TextBox"), element => (string?)element.Attribute(Xaml + "Name") == "PART_EditableTextBox");

        var items = FindStyle(theme, "DarkDropDownItem");
        var states = items.Descendants(Wpf + "Trigger").Select(trigger => (string?)trigger.Attribute("Property")).ToArray();
        Assert.Contains("IsSelected", states);
        Assert.Contains("IsHighlighted", states);
        Assert.Contains("IsEnabled", states);
    }

    private static XDocument Load(string name) =>
        XDocument.Load(Path.Combine(AppContext.BaseDirectory, "ThemeFixture", name + ".xaml"));

    private static XElement FindStyle(XDocument document, string key) =>
        Assert.Single(document.Descendants(Wpf + "Style"), style => (string?)style.Attribute(Xaml + "Key") == key);
}
