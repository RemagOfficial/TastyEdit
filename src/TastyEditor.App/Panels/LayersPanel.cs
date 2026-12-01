using System.Windows;
using System.Windows.Controls;

namespace TastyEditor.App.Panels;

/// <summary>The layer dock: one checkbox per layer of the open file — the stacked sub-areas the games
/// store inside one level, which this editor used to also call "levels", so "move it to level 2" read
/// like a request to change file — all shown by default, under a single <b>master checkbox</b> that
/// toggles the whole set. The master is a read-out of the rows rather than a second switch: ticked when
/// every layer is shown, empty when every layer is hidden, and filled-but-unticked (indeterminate) for a
/// mix, so one click always means "everything the other way" — from all-shown it hides them all, and
/// from a mix or an empty set it brings every layer back in one click.</summary>
///
/// <para>Toggling raises <see cref="VisibilityChanged"/> so the shell can push the hidden set to the
/// viewport; the master raises it once rather than once per checkbox, so hiding ten layers is one
/// redraw.</para>
public sealed class LayersPanel : StackPanel
{
    private readonly List<(int Layer, CheckBox Box)> _boxes = new();
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold };
    private readonly CheckBox _master = new()
    {
        Content = "All layers",
        IsThreeState = true,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 0, 0, 3),
    };
    private bool _bulk;          // the master ticks every box: that is one visibility change, not N

    public event Action? VisibilityChanged;

    public LayersPanel()
    {
        Margin = new Thickness(8, 6, 8, 6);
        _master.Click += (_, _) => ToggleAll();
    }

    /// <summary>Layer indices whose checkbox is unticked (hidden from the viewport).</summary>
    public IEnumerable<int> HiddenLayers => _boxes.Where(b => b.Box.IsChecked != true).Select(b => b.Layer);

    /// <summary>Rebuild the list for a freshly opened level with <paramref name="count"/> layers.</summary>
    public void Build(int count)
    {
        Children.Clear();
        _boxes.Clear();
        _title.Text = "Layers";
        Theme.Ref(_title, TextBlock.ForegroundProperty, Theme.KText);
        Children.Add(_title);

        // One layer has nothing to toggle together, so the master would only shadow its row.
        _master.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        Children.Add(_master);

        for (int i = 0; i < count; i++)
        {
            var cb = new CheckBox
            {
                Content = UiText.Layer(i),
                IsChecked = true,
                Margin = new Thickness(0, 1, 0, 1),
            };
            cb.Checked += (_, _) => Ticked();
            cb.Unchecked += (_, _) => Ticked();
            _boxes.Add((i, cb));
            Children.Add(cb);
        }
        Refresh();
    }

    private void Ticked()
    {
        if (_bulk) return;
        Refresh();
        VisibilityChanged?.Invoke();
    }

    /// <summary>The master's click, decided from the rows rather than from itself: WPF cycles a
    /// three-state box tick → filled → empty, which would turn "everything the other way" into two
    /// clicks from the all-shown state and a dead click from a mix.</summary>
    private void ToggleAll()
    {
        bool allShown = _boxes.Count > 0 && _boxes.All(b => b.Box.IsChecked == true);
        SetAll(!allShown);
    }

    private void SetAll(bool visible)
    {
        if (_boxes.Count == 0 || _boxes.All(b => (b.Box.IsChecked == true) == visible)) return;
        _bulk = true;
        foreach (var b in _boxes) b.Box.IsChecked = visible;
        _bulk = false;
        Refresh();
        VisibilityChanged?.Invoke();
    }

    /// <summary>Write the master back from the rows, and say how many are hidden in the header so the
    /// indeterminate box can be read as "some" rather than "unknown".</summary>
    private void Refresh()
    {
        int hidden = _boxes.Count(b => b.Box.IsChecked != true);
        _title.Text = hidden == 0 ? "Layers" : $"Layers · {hidden} hidden";
        _master.IsChecked = hidden == 0 ? (bool?)true
                      : hidden == _boxes.Count ? (bool?)false
                      : null;
    }
}
