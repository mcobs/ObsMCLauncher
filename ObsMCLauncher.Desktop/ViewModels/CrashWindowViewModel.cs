using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ObsMCLauncher.Desktop.Services;

namespace ObsMCLauncher.Desktop.ViewModels;

public partial class CrashWindowViewModel : ObservableObject
{
    private readonly TopLevel _topLevel;
    private readonly string _crashReport;

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    private string _crashReportText = string.Empty;

    [ObservableProperty]
    private string _logPathText = "不会自动保存日志，你可以点击右侧按钮导出。";

    public string CrashReport
    {
        get => CrashReportText;
        set => CrashReportText = value;
    }

    public CrashWindowViewModel(string summary, string crashReport, TopLevel topLevel)
    {
        _topLevel = topLevel;
        _summary = summary;
        _crashReport = crashReport;
        _crashReportText = crashReport;
    }

    [RelayCommand]
    private async Task Export()
    {
        var target = await StorageHelper.PickSaveTargetAsync(
            "导出崩溃日志",
            $"crash_{DateTime.Now:yyyyMMdd_HHmmss}.log",
            "log",
            new[]
            {
                new Avalonia.Platform.Storage.FilePickerFileType("日志文件") { Patterns = new[] { "*.log" } },
                new Avalonia.Platform.Storage.FilePickerFileType("文本文件") { Patterns = new[] { "*.txt" } },
                new Avalonia.Platform.Storage.FilePickerFileType("所有文件") { Patterns = new[] { "*.*" } }
            });
        if (target == null) return;

        try
        {
            await System.IO.File.WriteAllTextAsync(target.LocalPath, _crashReport ?? string.Empty);
            if (await target.CommitAsync())
                LogPathText = $"已导出到：{target.DisplayName}";
            else
            {
                target.Cleanup();
                LogPathText = "导出失败：写入所选位置失败";
            }
        }
        catch (Exception ex)
        {
            target.Cleanup();
            LogPathText = $"导出失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task Copy()
    {
        try
        {
            var clipboard = _topLevel.Clipboard;
            if (clipboard != null)
            {
                await clipboard.SetTextAsync(_crashReport ?? string.Empty);
            }
        }
        catch { }
    }

    [RelayCommand]
    private void Exit()
    {
        try
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.Shutdown(-1);
            }
            else
            {
                Environment.Exit(-1);
            }
        }
        catch
        {
            Environment.Exit(-1);
        }
    }
}
