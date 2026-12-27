using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using PadX.Core;
using PadX.Core.Configuration;

namespace PadX.App.ViewModels;

internal sealed class EditableZone : ObservableObject
{
    private readonly ZoneConfiguration source;
    private string name;
    private bool enabled;
    private Zone geometry;
    private string x = "", y = "", width = "", height = "";
    private string? geometryError;

    private readonly Func<IEnumerable<Zone>> neighbors;

    public EditableZone(ZoneConfiguration source, Func<IEnumerable<Zone>>? neighbors = null)
    {
        this.source = source;
        this.neighbors = neighbors ?? (() => []);
        name = source.DisplayName;
        enabled = source.Enabled;
        geometry = source.Geometry;
        UpdateGeometry(geometry);
    }

    public event Action? DraftChanged;
    public string Name
    {
        get => name;
        set
        {
            if (SetProperty(ref name, value))
                ChangedPresentation();
        }
    }

    public bool Enabled
    {
        get => enabled;
        set
        {
            if (SetProperty(ref enabled, value))
                ChangedPresentation();
        }
    }

    public string Status => Enabled ? "Enabled" : "Disabled";
    public string ToolTip => $"{Name} · {Status}";
    public Zone Geometry => geometry;
    public string X { get => x; set => SetCoordinate(ref x, value, nameof(X)); }
    public string Y { get => y; set => SetCoordinate(ref y, value, nameof(Y)); }
    public string Width { get => width; set => SetCoordinate(ref width, value, nameof(Width)); }
    public string Height { get => height; set => SetCoordinate(ref height, value, nameof(Height)); }
    public string? GeometryError => geometryError;

    public ZoneConfiguration Snapshot() => source with { DisplayName = Name, Enabled = Enabled, Geometry = Geometry };

    public Zone Constrain(Zone target) => ZoneEditorGeometry.Constrain(geometry, target, neighbors());

    public void UpdateGeometry(Zone value)
    {
        SetProperty(ref geometry, value, nameof(Geometry));
        SetProperty(ref x, value.X.ToString("G", CultureInfo.CurrentCulture), nameof(X));
        SetProperty(ref y, value.Y.ToString("G", CultureInfo.CurrentCulture), nameof(Y));
        SetProperty(ref width, value.Width.ToString("G", CultureInfo.CurrentCulture), nameof(Width));
        SetProperty(ref height, value.Height.ToString("G", CultureInfo.CurrentCulture), nameof(Height));
        SetProperty(ref geometryError, null, nameof(GeometryError));
    }

    private void SetCoordinate(ref string field, string value, string property)
    {
        if (!SetProperty(ref field, value, property))
            return;

        if (!Parse(X, out var left) || !Parse(Y, out var top) || !Parse(Width, out var w) || !Parse(Height, out var h))
            SetProperty(ref geometryError, "Enter a finite number in each geometry field.", nameof(GeometryError));
        else
        {
            var candidate = Geometry with { X = left, Y = top, Width = w, Height = h };
            if (ZoneEditorGeometry.IsValid(candidate, Geometry))
            {
                var limited = Constrain(candidate);
                if (limited != candidate)
                    UpdateGeometry(limited);
                else
                    SetProperty(ref geometry, candidate, nameof(Geometry));
                SetProperty(ref geometryError, null, nameof(GeometryError));
            }
            else
                SetProperty(ref geometryError,
                    "Keep the zone within 0–1 with dimensions of at least 0.02, or the existing smaller size.",
                    nameof(GeometryError));
        }

        DraftChanged?.Invoke();
    }

    private void ChangedPresentation()
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(ToolTip));
        DraftChanged?.Invoke();
    }

    private static bool Parse(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) && double.IsFinite(value);
}
