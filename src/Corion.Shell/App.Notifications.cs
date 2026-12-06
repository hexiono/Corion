using System.Diagnostics;
using System.Windows;

namespace Corion.Shell;

public partial class App
{
    private void ReceiveNotification(NotificationLaunch request)
    {
        if (exiting) return;
        if (!ProfilePaths.Matches(request.Profile))
        {
            try
            {
                var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Executable unavailable.");
                var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
                if (request.Profile is not null) start.ArgumentList.Add("--corion-profile=" + request.Profile);
                start.ArgumentList.Add("--corion-notice=" + request.Receipt); start.ArgumentList.Add("--corion-notice-action=" + request.Action); Process.Start(start);
            }
            catch (Exception error) { CrashLog.Write("Notice profile launch", error); }
            return;
        }
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                var receipt = await Task.Run(() => Services.NotificationReceipts.Consume(request));
                if (receipt is null) throw new InvalidOperationException("This notification expired, was already used, or its data was cleared.");
                if (receipt.Kind == "download") WindowsNotificationAdapter.OpenDownload(receipt, request.Action);
                else
                {
                    var owner = BrowserWindows.LastOrDefault(w => !w.IsPrivateWindow) ?? CreateBrowserWindow();
                    if (receipt.Kind == "downloads") owner.OpenNotificationDownloads();
                    else owner.OpenNotificationWatch();
                }
            }
            catch (Exception error) { CorionMessageBox.Show(error.Message, "Corion notification", MessageBoxButton.OK, MessageBoxImage.Information); }
        }));
    }
    private static bool HandleColdFileNotification(BrowserLaunchRequest launch)
    {
        if (launch.Action != BrowserLaunchAction.Notification || launch.NoticeAction is not ("open" or "folder")) return false;
        try
        {
            var receipt = new NotificationReceiptStore().Consume(new(launch.DestinationId!, launch.NoticeAction, launch.ProfileId));
            if (receipt is null) throw new InvalidOperationException("This download notification expired or was already used.");
            WindowsNotificationAdapter.OpenDownload(receipt, launch.NoticeAction);
        }
        catch (Exception error) { CorionMessageBox.Show(error.Message, "Corion notification", MessageBoxButton.OK, MessageBoxImage.Information); }
        return true;
    }
}
