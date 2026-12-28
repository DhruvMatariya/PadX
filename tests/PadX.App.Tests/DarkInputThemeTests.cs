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
    [InlineData("ApplicationProfilesView", 3)]
    [InlineData("TestTouchpadView", 4)]
    [InlineData("SettingsView", 0)]
    [InlineData("SharingDialog", 1)]
    [InlineData("PresetNameDialog", 2)]
    public void PageInputsOptInToDarkTemplates(string page, int minimumInputs)
    {
        var document = Load(page);
        var inputs = document.Descendants().Where(element =>
            element.Name.Namespace == Wpf && element.Name.LocalName is "TextBox" or "ComboBox" or "CheckBox").ToArray();
        Assert.True(inputs.Length >= minimumInputs);
        foreach (var input in inputs)
        {
            var requiredStyle = input.Name.LocalName switch
            {
                "TextBox" => "DarkTextInput",
                "ComboBox" => "DarkDropDown",
                _ => "DarkCheckBox"
            };
            AssertUsesSharedStyle(document, input, requiredStyle);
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

    [Theory]
    [InlineData("DashboardView")]
    [InlineData("ZoneEditorView")]
    [InlineData("GesturesView")]
    [InlineData("ApplicationProfilesView")]
    [InlineData("SettingsView")]
    [InlineData("ConfigurationDialog")]
    [InlineData("SharingDialog")]
    [InlineData("PresetNameDialog")]
    [InlineData("TestTouchpadView")]
    public void ButtonsAndExpandersUseSharedTemplates(string view)
    {
        var document = Load(view);
        foreach (var button in document.Descendants(Wpf + "Button"))
            AssertUsesSharedStyle(document, button, "DarkButton", "PrimaryButton", "DestructiveButton");
        foreach (var expander in document.Descendants(Wpf + "Expander"))
        {
            if (view == "ZoneEditorView" && (string?)expander.Attribute("Style") == "{StaticResource PropertyDisclosure}")
            {
                var disclosure = FindStyle(document, "PropertyDisclosure");
                var toggle = Assert.Single(disclosure.Descendants(Wpf + "ToggleButton"));
                Assert.Equal("{StaticResource DarkExpanderToggle}", (string?)toggle.Attribute("Style"));
                Assert.Equal("{Binding IsExpanded, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}",
                    (string?)toggle.Attribute("IsChecked"));
                Assert.Contains(disclosure.Descendants(Wpf + "ContentPresenter"),
                    content => (string?)content.Attribute(Xaml + "Name") == "PropertyDetails");
            }
            else
                AssertUsesSharedStyle(document, expander, "DarkExpander");
        }
    }

    [Fact]
    public void SharedButtonTemplateHasReadableDisabledAndFocusStates()
    {
        var theme = Load("Theme");
        var template = Assert.Single(theme.Descendants(Wpf + "ControlTemplate"),
            element => (string?)element.Attribute(Xaml + "Key") == "DarkButtonTemplate");
        foreach (var state in new[] { "IsEnabled", "IsKeyboardFocused", "IsMouseOver", "IsPressed" })
            Assert.Contains(template.Descendants(Wpf + "Trigger"), element => (string?)element.Attribute("Property") == state);
        Assert.Equal("{StaticResource DarkButtonTemplate}",
            (string?)Assert.Single(FindStyle(theme, "DarkButton").Elements(Wpf + "Setter"),
                element => (string?)element.Attribute("Property") == "Template").Attribute("Value"));
    }

    [Fact]
    public void EditorToolbarsKeepSyncAndScopeRecoveryControlsToTheirPages()
    {
        static string?[] Commands(XDocument view) => view.Descendants(Wpf + "Button")
            .Select(button => (string?)button.Attribute("Command")).ToArray();

        var gestures = Commands(Load("GesturesView"));
        var dashboard = Commands(Load("DashboardView"));
        var zones = Commands(Load("ZoneEditorView"));
        Assert.DoesNotContain("{Binding Reader.RestartCommand}", gestures);
        Assert.Contains("{Binding RestartCommand}", dashboard);
        Assert.DoesNotContain(gestures.Concat(zones).Concat(dashboard),
            command => command?.Contains("RetrySyncCommand") == true);
        Assert.DoesNotContain("{Binding ResetDraftCommand}", zones);
        Assert.Contains("{Binding RestoreDefaultZonesCommand}", zones);
        Assert.DoesNotContain(Load("ZoneEditorView").Descendants(Wpf + "Button"),
            button => (string?)button.Attribute("Content") == "Reset Draft");
    }

    private static XDocument Load(string name) =>
        XDocument.Load(Path.Combine(AppContext.BaseDirectory, "ThemeFixture", name + ".xaml"));

    private static void AssertUsesSharedStyle(XDocument document, XElement control, params string[] sharedStyles)
    {
        var reference = (string?)control.Attribute("Style");
        var sharedReferences = sharedStyles.Select(key => $"{{StaticResource {key}}}").ToArray();
        if (sharedReferences.Contains(reference))
            return;

        const string prefix = "{StaticResource ";
        Assert.NotNull(reference);
        Assert.StartsWith(prefix, reference);
        Assert.EndsWith("}", reference);
        var localStyle = FindStyle(document, reference[prefix.Length..^1]);
        Assert.Contains((string?)localStyle.Attribute("BasedOn"), sharedReferences);
        Assert.DoesNotContain(localStyle.Elements(Wpf + "Setter"),
            setter => (string?)setter.Attribute("Property") == "Template");
    }

    private static XElement FindStyle(XDocument document, string key) =>
        Assert.Single(document.Descendants(Wpf + "Style"), style => (string?)style.Attribute(Xaml + "Key") == key);
}
