using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DPlayer.Models;
using DPlayer.ViewModels;
using DPlayer.Views.Theming;

namespace DPlayer.Views.Dialogs;

public sealed record NewPlaylistDialogResult(string Name, SmartPlaylistRule? SmartRule);

/// <summary>
/// Phase 43 新建歌单（普通 / 智能）与编辑智能规则共享对话框。
/// 纯状态联动委托给 <see cref="NewPlaylistDialogState"/>，本类仅负责控件同步与模态生命周期。
/// </summary>
public partial class NewPlaylistDialog : Window
{
    private readonly NewPlaylistDialogState _state;
    private bool _suppressNameTextChanged;
    private bool _suppressSelectionEvents;

    public NewPlaylistDialogResult? Result { get; private set; }

    public NewPlaylistDialog()
        : this(NewPlaylistDialogState.CreateForNew())
    {
    }

    public NewPlaylistDialog(NewPlaylistDialogState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _state = state;

        InitializeComponent();

        var dialogTitle = _state.IsEditMode ? "编辑智能规则" : "新建歌单";
        Title = dialogTitle;
        DialogTitleBar.Title = dialogTitle;
        ConfirmButton.Content = _state.IsEditMode ? "保存" : "创建";

        PresetComboBox.ItemsSource = SmartPlaylistPresetCatalog.All;
        SyncViewFromState(updateNameBox: true);

        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ThemeManager.RegisterWindow(this, isDialog: true);
    }

    public static NewPlaylistDialogResult? ShowCreate(Window? owner)
    {
        var dialog = new NewPlaylistDialog(NewPlaylistDialogState.CreateForNew())
        {
            Owner = owner,
        };
        return dialog.ShowDialog() == true ? dialog.Result : null;
    }

    public static NewPlaylistDialogResult? ShowEdit(
        Window? owner,
        string currentName,
        SmartPlaylistRule currentRule)
    {
        ArgumentNullException.ThrowIfNull(currentRule);

        var dialog = new NewPlaylistDialog(
            NewPlaylistDialogState.CreateForEdit(currentName, currentRule))
        {
            Owner = owner,
        };
        return dialog.ShowDialog() == true ? dialog.Result : null;
    }

    private void SyncViewFromState(bool updateNameBox)
    {
        _suppressSelectionEvents = true;
        try
        {
            TypePanel.Visibility = _state.IsEditMode ? Visibility.Collapsed : Visibility.Visible;
            NormalTypeRadio.IsChecked = !_state.IsSmartPlaylist;
            SmartTypeRadio.IsChecked = _state.IsSmartPlaylist;

            PresetPanel.Visibility = _state.IsSmartPlaylist ? Visibility.Visible : Visibility.Collapsed;
            PresetComboBox.SelectedItem = _state.CurrentDescriptor;

            if (_state.IsSmartPlaylist && _state.HasParameters)
            {
                ParameterPanel.Visibility = Visibility.Visible;
                ParameterLabelText.Text = _state.ParameterLabel;
                if (!ReferenceEquals(ParameterComboBox.ItemsSource, _state.ParameterOptions))
                {
                    ParameterComboBox.ItemsSource = _state.ParameterOptions;
                }

                ParameterComboBox.SelectedItem = FindSelectedParameterOption();
            }
            else
            {
                ParameterPanel.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            _suppressSelectionEvents = false;
        }

        if (updateNameBox && !string.Equals(NameBox.Text, _state.Name, StringComparison.Ordinal))
        {
            _suppressNameTextChanged = true;
            try
            {
                NameBox.Text = _state.Name;
            }
            finally
            {
                _suppressNameTextChanged = false;
            }
        }
    }

    private SmartPlaylistParameterOption? FindSelectedParameterOption()
    {
        foreach (var option in _state.ParameterOptions)
        {
            if (option.Value == _state.SelectedParameterValue)
                return option;
        }

        return _state.ParameterOptions.Count > 0 ? _state.ParameterOptions[0] : null;
    }

    private void NameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressNameTextChanged)
            return;

        _state.SetUserEnteredName(NameBox.Text);
    }

    private void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        Confirm();
        e.Handled = true;
    }

    private void PlaylistTypeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressSelectionEvents || !IsInitialized)
            return;

        _state.SetIsSmartPlaylist(SmartTypeRadio.IsChecked == true);
        SyncViewFromState(updateNameBox: true);
    }

    private void PresetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvents)
            return;

        if (PresetComboBox.SelectedItem is not SmartPlaylistPresetDescriptor descriptor)
            return;

        _state.SelectPreset(descriptor.Preset);
        SyncViewFromState(updateNameBox: true);
    }

    private void ParameterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvents)
            return;

        if (ParameterComboBox.SelectedItem is not SmartPlaylistParameterOption option)
            return;

        _state.SelectParameter(option.Value);
        SyncViewFromState(updateNameBox: true);
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => Confirm();

    private void Confirm()
    {
        if (DialogResult == true)
            return;

        var (name, smartRule) = _state.BuildResult();
        Result = new NewPlaylistDialogResult(name, smartRule);
        DialogResult = true;
    }
}
