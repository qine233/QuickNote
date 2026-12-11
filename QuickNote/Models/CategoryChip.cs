using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace QuickNote.Models;

/// <summary>
/// A category chip: the name plus the two things the user can mark on it.
///
/// The colour is a left-edge strip rather than a filled button on purpose - a
/// wall of coloured boxes is worse to scan than the quiet grey chips, but a 3 px
/// tab on the edge is enough to recognise a frequent category at a glance.
/// <see cref="StartsSection"/> draws a divider in front of the chip, which is
/// how related categories are kept apart without a second list.
/// </summary>
public class CategoryChip : INotifyPropertyChanged
{
    public CategoryChip(string name, string color = "", bool startsSection = false, bool hidden = false)
    {
        Name = name;
        _color = color ?? "";
        _startsSection = startsSection;
        _hidden = hidden;
    }

    public string Name { get; }

    private string _color;
    /// <summary>"#RRGGBB", or empty for no marking.</summary>
    public string Color
    {
        get => _color;
        set
        {
            if (_color == value)
                return;
            _color = value ?? "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(ColorBrush));
            OnPropertyChanged(nameof(HasColor));
        }
    }

    private bool _startsSection;
    public bool StartsSection
    {
        get => _startsSection;
        set
        {
            if (_startsSection == value)
                return;
            _startsSection = value;
            OnPropertyChanged();
        }
    }

    private bool _hidden;
    /// <summary>
    /// Tucked away: the chip is out of the list and its scripts are out of 全部,
    /// but search keeps reaching them, which is the whole point of hiding a
    /// category instead of deleting it.
    /// </summary>
    public bool IsHidden
    {
        get => _hidden;
        set
        {
            if (_hidden == value)
                return;
            _hidden = value;
            OnPropertyChanged();
        }
    }

    public bool HasColor => ColorBrush != null;

    private Brush? _brush;
    private string? _brushFor;

    /// <summary>
    /// Parsed on demand and cached: the template asks for this on every layout
    /// pass, and building a brush each time would be pure garbage. Null for "no
    /// colour" and for anything unparsable, which keeps a corrupt settings row
    /// from taking the chip down.
    /// </summary>
    public Brush? ColorBrush
    {
        get
        {
            if (_brushFor == _color)
                return _brush;

            _brushFor = _color;
            _brush = ParseBrush(_color);
            return _brush;
        }
    }

    private static Brush? ParseBrush(string color)
    {
        if (string.IsNullOrWhiteSpace(color))
            return null;

        try
        {
            var parsed = (Color)ColorConverter.ConvertFromString(color);
            var brush = new SolidColorBrush(parsed);
            brush.Freeze();
            return brush;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// The editable category ComboBox turns items into text; without this it
    /// would show the type name.
    /// </summary>
    public override string ToString() => Name;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
