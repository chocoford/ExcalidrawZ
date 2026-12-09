using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace ExcalidrawZ.App.Views;

public sealed partial class DrawingExportView
{
    public async Task<ArchiveExportOptions?> RequestArchiveAccessAsync(int count, Func<Task<string?>> systemUnlock, CancellationToken token)
    {
        TaskCompletionSource<ArchiveExportOptions?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StackPanel panel = new() { Spacing = 12, Width = 328 };
        panel.Children.Add(new TextBlock { Text = AppText.Get("LockedDrawings_5fd8064"), FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = AppText.Format("LockedDrawingsCanBeIncluded_346845c", count), TextWrapping = TextWrapping.Wrap });
        CheckBox include = new() { Content = AppText.Get("IncludeLockedDrawings_7015e9f") }; panel.Children.Add(include);
        StackPanel access = new() { Spacing = 8, Visibility = Visibility.Collapsed };
        PasswordBox key = new() { PlaceholderText = AppText.Get("RecoveryKey_69b9692"), PasswordRevealMode = PasswordRevealMode.Peek };
        Button hello = new() { Content = AppText.Get("UseWindowsHello_4ed0e04"), HorizontalAlignment = HorizontalAlignment.Stretch };
        access.Children.Add(key); access.Children.Add(hello); panel.Children.Add(access);
        TextBlock error = new() { TextWrapping = TextWrapping.Wrap }; panel.Children.Add(error);
        Button export = new() { Content = AppText.Get("Export"), HorizontalAlignment = HorizontalAlignment.Right, Style = (Style)Application.Current.Resources["AccentButtonStyle"] }; panel.Children.Add(export);
        include.Checked += (_, _) => access.Visibility = Visibility.Visible;
        include.Unchecked += (_, _) => access.Visibility = Visibility.Collapsed;
        Flyout flyout = new() { Content = panel, Placement = FlyoutPlacementMode.Bottom };
        string? verifiedKey = null;
        hello.Click += async (_, _) =>
        {
            hello.IsEnabled = false;
            try { verifiedKey = await systemUnlock(); if (verifiedKey is not null) { hello.Content = AppText.Get("Unlocked_531c7b2"); key.Visibility = Visibility.Collapsed; } }
            catch (Exception failure) { error.Text = failure.Message; }
            finally { hello.IsEnabled = true; }
        };
        export.Click += (_, _) =>
        {
            string? value = include.IsChecked == true ? verifiedKey ?? key.Password : null;
            try
            {
                if (include.IsChecked == true) _ = LockedContentEnvelope.ParseRecoveryKey(value!);
                completion.TrySetResult(new(include.IsChecked == true, value)); flyout.Hide();
            }
            catch (Exception failure) when (failure is ArgumentException or FormatException) { error.Text = failure.Message; }
        };
        flyout.Closed += (_, _) => completion.TrySetResult(null);
        using var registration = token.Register(() => DispatcherQueue.TryEnqueue(() => { completion.TrySetCanceled(token); flyout.Hide(); }));
        flyout.ShowAt(ArchiveRouteButton);
        try { return await completion.Task; }
        finally { key.Password = ""; }
    }
}
