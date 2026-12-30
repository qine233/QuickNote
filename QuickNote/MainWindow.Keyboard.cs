using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using QuickNote.Models;
using QuickNote.Services;

namespace QuickNote;

public partial class MainWindow
{
    private readonly GlobalHotkeyService _hotkeyService = new();
    private int _keyboardIndex = -1;

    private void InitializeHotkeyAndKeyboard()
    {
        SourceInitialized += (_, _) =>
        {
            _hotkeyService.Attach(this);
            _hotkeyService.Pressed += (_, _) => OnGlobalHotkeyPressed();
            ApplyGlobalHotkey(_settings.GlobalHotkey, notifyOnError: false);
        };

        _viewModel.Scripts.CollectionChanged += (_, _) => ResetKeyboardSelection();
    }

    public void ApplyGlobalHotkey(string? hotkeyText, bool notifyOnError = true)
    {
        if (!_hotkeyService.Apply(hotkeyText, out var error) && notifyOnError && !string.IsNullOrEmpty(error))
            _viewModel.ShowToast(error);
    }

    private void OnGlobalHotkeyPressed()
    {
        if (_dockEnabled)
        {
            if (_dockShown && IsActive)
            {
                var right = GetDockRightDip();
                if (right > 0)
                {
                    _dockShown = false;
                    Topmost = false;
                    AnimateLeft(right - 6);
                }
            }
            else
            {
                var right = GetDockRightDip();
                if (right > 0)
                {
                    Show();
                    WindowState = WindowState.Normal;
                    _dockShown = true;
                    Topmost = true;
                    AnimateLeft(right - Width);
                    Activate();
                    FocusSearchBox();
                }
            }
            return;
        }

        if (IsVisible && IsActive)
        {
            HideToTray();
        }
        else
        {
            ShowFromTray();
            FocusSearchBox();
        }
    }

    private void FocusSearchBox()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }), DispatcherPriority.Input);
    }

    private void ResetKeyboardSelection()
    {
        if (_keyboardIndex >= 0 && _keyboardIndex < _viewModel.Scripts.Count)
            _viewModel.Scripts[_keyboardIndex].IsKeyboardActive = false;
        _keyboardIndex = -1;
    }

    private void MoveKeyboardSelection(int delta)
    {
        var count = _viewModel.Scripts.Count;
        if (count == 0)
            return;

        if (_keyboardIndex >= 0 && _keyboardIndex < count)
            _viewModel.Scripts[_keyboardIndex].IsKeyboardActive = false;

        if (_keyboardIndex < 0)
            _keyboardIndex = delta > 0 ? 0 : count - 1;
        else
            _keyboardIndex = Math.Clamp(_keyboardIndex + delta, 0, count - 1);

        var active = _viewModel.Scripts[_keyboardIndex];
        active.IsKeyboardActive = true;

        var scroll = GetScriptScrollViewer();
        if (scroll != null)
        {
            if (_keyboardIndex < scroll.VerticalOffset)
                scroll.ScrollToVerticalOffset(_keyboardIndex);
            else if (_keyboardIndex >= scroll.VerticalOffset + scroll.ViewportHeight)
                scroll.ScrollToVerticalOffset(Math.Max(0, _keyboardIndex - scroll.ViewportHeight + 1));
        }

        if (_keyboardIndex >= count - 5)
            _viewModel.LoadMoreScripts();
    }

    private bool HandleKeyboardWorkflow(KeyEventArgs e)
    {
        if (_viewModel.IsEditing || _viewModel.IsClipboardOpen || _viewModel.IsImporting)
            return false;

        // Ctrl+F -> focus search box
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            FocusSearchBox();
            e.Handled = true;
            return true;
        }

        // Ctrl+N -> new script
        if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control && _viewModel.IsScriptsTab)
        {
            _viewModel.AddScriptCommand.Execute(null);
            e.Handled = true;
            return true;
        }

        if (!_viewModel.IsScriptsTab)
            return false;

        if (e.Key == Key.Down)
        {
            HideScriptPreview();
            MoveKeyboardSelection(1);
            e.Handled = true;
            return true;
        }

        if (e.Key == Key.Up)
        {
            HideScriptPreview();
            MoveKeyboardSelection(-1);
            e.Handled = true;
            return true;
        }

        if (e.Key == Key.Enter && !_viewModel.IsBatchMode && _viewModel.Scripts.Count > 0)
        {
            var index = _keyboardIndex >= 0 && _keyboardIndex < _viewModel.Scripts.Count ? _keyboardIndex : 0;
            var target = _viewModel.Scripts[index];
            _viewModel.CopyScriptCommand.Execute(target);

            if (_settings.AutoHideAfterCopy)
            {
                if (_dockEnabled)
                {
                    var right = GetDockRightDip();
                    if (right > 0)
                    {
                        _dockShown = false;
                        Topmost = false;
                        AnimateLeft(right - 6);
                    }
                }
                else
                {
                    HideToTray();
                }
            }

            e.Handled = true;
            return true;
        }

        if (e.Key == Key.Escape)
        {
            if (_viewModel.IsBatchMode)
            {
                _viewModel.IsBatchMode = false;
                e.Handled = true;
                return true;
            }
            if (!string.IsNullOrEmpty(_viewModel.SearchText))
            {
                _viewModel.SearchText = string.Empty;
                ResetKeyboardSelection();
                e.Handled = true;
                return true;
            }

            HideToTray();
            e.Handled = true;
            return true;
        }

        return false;
    }
}
