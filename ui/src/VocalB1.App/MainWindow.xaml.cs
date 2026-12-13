using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VocalB1.App.Controls;
using VocalB1.App.Services;
using VocalB1.App.ViewModels;
using VocalB1.Core.Serialization;

namespace VocalB1.App;

public partial class MainWindow : Window
{
    // Dialog entrance geometry, kept next to the animation so the XAML width and the target
    // width can never drift apart (reading DialogPanel.Width mid-animation returns the animated
    // value, which silently shortens the next opening).
    private const double DialogPanelWidth = 460;
    private const double DialogCollapsedWidth = 2;

    private MainViewModel? _viewModel;

    // Press-and-hold panning: the timer keeps the piano roll moving at a constant speed while a
    // direction button is held down, instead of one jump per click.
    private readonly DispatcherTimer _rollHoldTimer = new(DispatcherPriority.Input)
    {
        Interval = TimeSpan.FromMilliseconds(16),
    };
    private double _rollHoldPanPerTick;
    private double _rollHoldRowsPerTick;
    private double _rollHoldRowsPending;

    public MainWindow()
    {
        InitializeComponent();

        // The window only has to fit the screen: opening at the full design size on a smaller
        // desktop would cut parts of the UI off.
        var workArea = SystemParameters.WorkArea;
        Width = Math.Min(Width, workArea.Width);
        Height = Math.Min(Height, workArea.Height);

        DataContextChanged += (_, _) => AttachViewModel();
        Loaded += (_, _) =>
        {
            _viewModel?.BeginLanguageSelection();
            LanguageService.Apply(this);
        };
        _rollHoldTimer.Tick += (_, _) => AdvanceRollHold();
        Deactivated += (_, _) => StopRollHold();
        Closing += OnWindowClosing;
    }

    // The layout is authored for a 1480x900 window and stays fully usable down to the floor set by
    // MainWindow's MinWidth / MinHeight, where the panes have shrunk as far as they can.
    private void AttachViewModel()
    {
        if (_viewModel is not null)
            _viewModel.Logs.CollectionChanged -= OnLogsChanged;

        _viewModel = DataContext as MainViewModel;

        if (_viewModel is not null)
            _viewModel.Logs.CollectionChanged += OnLogsChanged;
    }

    private void OnLogsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        // Scroll after the ItemsControl finishes its own collection-changed pass; scrolling synchronously
        // here makes the item-container generator observe a half-applied collection and throw.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (LogList.Items.Count > 0)
                LogList.ScrollIntoView(LogList.Items[0]);
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void OnRollEditCommitted(object? sender, EventArgs e) => _viewModel?.OnRollEdited();

    // Pan / pitch scroll: the piano roll keeps its own view state, so the buttons drive it directly.
    // A press nudges once and then keeps moving until the mouse button is released.
    private void OnRollPanLeft(object sender, MouseButtonEventArgs e) => StartRollHold(-0.05, -0.5, 0, 0);

    private void OnRollPanRight(object sender, MouseButtonEventArgs e) => StartRollHold(0.05, 0.5, 0, 0);

    private void OnRollScrollUp(object sender, MouseButtonEventArgs e) => StartRollHold(0, 0, 1, 8);

    private void OnRollScrollDown(object sender, MouseButtonEventArgs e) => StartRollHold(0, 0, -1, -8);

    private void OnRollHoldMouseUp(object sender, MouseButtonEventArgs e) => StopRollHold();

    private void OnRollHoldLostCapture(object sender, MouseEventArgs e) => StopRollHold();

    /// <summary>
    /// Starts the constant-speed move: an immediate nudge (so a plain click still works) followed by a
    /// per-frame step until the button is released.
    /// </summary>
    private void StartRollHold(double firstPan, double panPerSecond, int firstRows, double rowsPerSecond)
    {
        StopRollHold();
        if (firstPan != 0)
            PianoRoll.PanBeats(firstPan);
        if (firstRows != 0)
            PianoRoll.ScrollPitchRows(firstRows);

        _rollHoldPanPerTick = panPerSecond * 0.016;
        _rollHoldRowsPerTick = rowsPerSecond * 0.016;
        _rollHoldRowsPending = 0;
        _rollHoldTimer.Start();
    }

    private void AdvanceRollHold()
    {
        if (_rollHoldPanPerTick != 0)
            PianoRoll.PanBeats(_rollHoldPanPerTick);

        if (_rollHoldRowsPerTick == 0)
            return;

        _rollHoldRowsPending += _rollHoldRowsPerTick;
        var rows = (int)_rollHoldRowsPending;
        if (rows == 0)
            return;

        _rollHoldRowsPending -= rows;
        PianoRoll.ScrollPitchRows(rows);
    }

    private void StopRollHold()
    {
        _rollHoldTimer.Stop();
        _rollHoldPanPerTick = 0;
        _rollHoldRowsPerTick = 0;
        _rollHoldRowsPending = 0;
    }

    private void OnLyricInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        if (sender is TextBox box)
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        _viewModel?.CommitLyricCommand.Execute(null);
        e.Handled = true;
    }

    private void OnLyricInputLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box)
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        _viewModel?.CommitLyricCommand.Execute(null);
    }

    private void OnRollNoteAddRequested(object? sender, NoteAddEventArgs e) =>
        _viewModel?.AddNoteAt(e.Beat, e.Semitone);

    private void OnRollNoteDrawRequested(object? sender, NoteDrawEventArgs e) =>
        _viewModel?.DrawNoteAt(e.BeatStart, e.BeatEnd, e.Semitone);

    private void OnRollPlayheadGrabbed(object? sender, EventArgs e)
    {
        if (sender is PianoRollView { PlayheadBeat: { } beat })
            _viewModel?.SeekToBeat(beat);
    }

    /// <summary>While a voicebank is decomposed or a render runs the overlay is modal: shortcuts are swallowed.</summary>
    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (IsModalOverlayActive)
            e.Handled = true;
    }

    /// <summary>True while an overlay owns the window (decomposition, render or an in-window dialog).</summary>
    private bool IsModalOverlayActive =>
        _viewModel?.IsAnalyzingVoicebank == true
        || _viewModel?.IsRendering == true
        || _viewModel?.IsDialogOpen == true;

    /// <summary>Moves keyboard focus onto the overlay so no editor keeps receiving text input.</summary>
    private void OnAnalysisOverlayIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is UIElement overlay && e.NewValue is true)
            overlay.Focus();
    }

    /// <summary>
    /// Runs the question dialog entrance every time it opens: the hairline holds still for a beat,
    /// the panel opens to both sides, the old hairline drifts left while fading, and finally the new
    /// content slides in from the right. Driving it from code keeps it reliable, since style triggers
    /// inside a collapsed overlay did not always fire.
    /// </summary>
    private void OnDialogOverlayIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not FrameworkElement overlay)
            return;

        if (e.NewValue is not true)
        {
            // Drop every entrance animation so the next opening starts from the XAML base values
            // instead of the held end values of the previous run.
            overlay.BeginAnimation(OpacityProperty, null);
            DialogPanel.BeginAnimation(WidthProperty, null);
            DialogHairline.BeginAnimation(OpacityProperty, null);
            DialogHairlineShift.BeginAnimation(TranslateTransform.XProperty, null);
            DialogContent.BeginAnimation(OpacityProperty, null);
            DialogContentShift.BeginAnimation(TranslateTransform.XProperty, null);
            return;
        }

        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var easeInOut = new CubicEase { EasingMode = EasingMode.EaseInOut };

        // The scrim fades in instead of snapping, which keeps the hairline readable while it appears.
        overlay.Opacity = 0;
        overlay.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)) { EasingFunction = easeOut });

        // 1) Hairline phase: the collapsed "old window" holds still long enough to be seen.
        var hold = TimeSpan.FromMilliseconds(100);

        // 2) Opening phase: a symmetric curve keeps the sideways expansion visible.
        var expand = TimeSpan.FromMilliseconds(180);
        DialogPanel.BeginAnimation(WidthProperty,
            new DoubleAnimation(DialogCollapsedWidth, DialogPanelWidth, expand)
            { BeginTime = hold, EasingFunction = easeInOut });

        // 3) The hairline fades while drifting left, overlapping the opening phase.
        var hairlineFade = TimeSpan.FromMilliseconds(150);
        DialogHairline.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, 0, hairlineFade) { BeginTime = hold });
        DialogHairlineShift.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(0, -46, hairlineFade) { BeginTime = hold });

        // 4) The new content slides in from the right once the panel is mostly open.
        var contentDelay = hold + TimeSpan.FromMilliseconds(80);
        var slide = TimeSpan.FromMilliseconds(180);
        DialogContent.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, slide) { BeginTime = contentDelay });
        DialogContentShift.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(56, 0, slide) { BeginTime = contentDelay, EasingFunction = easeOut });
    }

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        // The analysis/render overlay is modal; a file dragged in must not bypass it.
        if (IsModalOverlayActive)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = IsDroppable(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>Project files, UTAU sequences and external node scripts can be dropped.</summary>
    private static bool IsDroppable(IDataObject data) =>
        data.GetDataPresent(DataFormats.FileDrop)
        && data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths
        && File.Exists(paths[0])
        && (ProjectJson.IsProjectFile(paths[0])
            || string.Equals(Path.GetExtension(paths[0]), ".ust", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetExtension(paths[0]), ".py", StringComparison.OrdinalIgnoreCase));

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (IsModalOverlayActive)
            return;

        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths)
            return;

        var path = paths[0];
        if (!File.Exists(path))
            return;

        if (ProjectJson.IsProjectFile(path))
            Dispatcher.BeginInvoke(new Action(() => _viewModel?.OpenProjectFromPath(path)));
        else if (string.Equals(Path.GetExtension(path), ".ust", StringComparison.OrdinalIgnoreCase))
            Dispatcher.BeginInvoke(new Action(() => _viewModel?.ImportUstFromPath(path)));
        else if (string.Equals(Path.GetExtension(path), ".py", StringComparison.OrdinalIgnoreCase))
            Dispatcher.BeginInvoke(new Action(() => _viewModel?.InstallScriptFromPath(path)));
    }

    /// <summary>Dragging a dot inside the node preview writes the new beat/value back to the curve.</summary>
    private void OnPreviewPointDragged(object sender, PreviewPointDragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: NodeRow row })
            row.MoveCurvePoint(e.Index, e.Beat, e.Value);
    }

    // ------------------------------------------------- main tab switching animation

    private bool _tabSwitchRunning;

    /// <summary>
    /// Intercepts tab clicks so the old page can slide out to the left before the new one enters
    /// from the right; a plain selection change would swap the content instantly.
    /// </summary>
    private void OnMainTabsPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_tabSwitchRunning || e.OriginalSource is not DependencyObject source)
            return;

        var item = FindAncestor<TabItem>(source);
        if (item is null || item == MainTabs.SelectedItem || !item.IsEnabled)
            return;

        var index = MainTabs.Items.IndexOf(item);
        if (index < 0)
            return;

        e.Handled = true;
        SwitchTabAnimated(index);
    }

    private void SwitchTabAnimated(int targetIndex)
    {
        if (MainTabs.Template?.FindName("PART_SelectedContentHost", MainTabs) is not ContentPresenter host)
        {
            MainTabs.SelectedIndex = targetIndex;
            return;
        }

        _tabSwitchRunning = true;
        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };
        var shift = new TranslateTransform();
        host.RenderTransform = shift;

        // Old page leaves to the left while fading out.
        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(90)) { EasingFunction = easeIn };
        fadeOut.Completed += (_, _) =>
        {
            MainTabs.SelectedIndex = targetIndex;

            // New page enters from the right.
            shift.X = 32;
            host.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = easeOut });
            var slide = new DoubleAnimation(32, 0, TimeSpan.FromMilliseconds(160)) { EasingFunction = easeOut };
            slide.Completed += (_, _) =>
            {
                host.BeginAnimation(OpacityProperty, null);
                shift.BeginAnimation(TranslateTransform.XProperty, null);
                host.Opacity = 1;
                shift.X = 0;
                _tabSwitchRunning = false;
            };
            shift.BeginAnimation(TranslateTransform.XProperty, slide);
        };
        host.BeginAnimation(OpacityProperty, fadeOut);
        shift.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(0, -32, TimeSpan.FromMilliseconds(90)) { EasingFunction = easeIn });
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T match)
                return match;
            node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        // A dialog owns the window while it is open: closing is deferred until it is answered.
        if (_viewModel?.IsDialogOpen == true)
        {
            e.Cancel = true;
            return;
        }
        if (_viewModel is not null && !_viewModel.ConfirmDiscardChanges("退出"))
            e.Cancel = true;
    }
}
