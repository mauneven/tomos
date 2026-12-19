using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Runtime;
using System.Runtime.InteropServices;

namespace Tomos;

/// Deterministic memory hygiene helpers for WinUI 3 + .NET 8:
/// - Detaches departing Image.Source surfaces so WIC/D2D/DComp textures release immediately.
/// - Runs coalesced post-startup compacting GC + Working Set trim.
/// - Trims aggressively on book close and window minimize.
public static class MemoryHelper
{
    private static DateTime _lastSoftTrimUtc = DateTime.MinValue;
    private static int _trimRunning;
    private static CancellationTokenSource? _scheduledTrimCts;
    private static readonly object ScheduleLock = new();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSizeEx(
        IntPtr hProcess,
        IntPtr dwMinimumWorkingSetSize,
        IntPtr dwMaximumWorkingSetSize,
        uint flags);

    /// Walks visual + logical descendants and clears Image.Source so WinUI 3 releases
    /// underlying WIC/D2D/Composition bitmap surfaces immediately before removing subtrees.
    public static void DetachImagesRecursive(DependencyObject? root)
    {
        if (root is null) return;

        if (root is Image img)
        {
            img.Source = null;
            return;
        }

        // Logical children first (handles elements not yet in live visual tree or collapsed)
        if (root is Panel panel)
        {
            var children = panel.Children;
            for (int i = 0; i < children.Count; i++)
                DetachImagesRecursive(children[i]);
        }
        else if (root is Border border)
        {
            if (border.Child is not null)
                DetachImagesRecursive(border.Child);
        }
        else if (root is ScrollViewer sv)
        {
            if (sv.Content is DependencyObject svChild)
                DetachImagesRecursive(svChild);
        }
        else if (root is ContentControl cc)
        {
            if (cc.Content is DependencyObject ccChild)
                DetachImagesRecursive(ccChild);
        }
        else if (root is ItemsControl ic)
        {
            var items = ic.Items;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] is DependencyObject itemDep)
                    DetachImagesRecursive(itemDep);
            }
        }

        // Visual tree fallback for templated controls
        try
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
                DetachImagesRecursive(VisualTreeHelper.GetChild(root, i));
        }
        catch { }
    }

    public static void ScheduleTrim(Func<bool> isCancelled, int delayMs = 1800, bool aggressive = true)
    {
        CancellationToken token;
        lock (ScheduleLock)
        {
            _scheduledTrimCts?.Cancel();
            _scheduledTrimCts?.Dispose();
            _scheduledTrimCts = new CancellationTokenSource();
            token = _scheduledTrimCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, token);
                if (!token.IsCancellationRequested && !isCancelled())
                    TrimMemory(aggressive);
            }
            catch { }
        });
    }

    public static void CancelScheduledTrim()
    {
        lock (ScheduleLock)
        {
            _scheduledTrimCts?.Cancel();
            _scheduledTrimCts?.Dispose();
            _scheduledTrimCts = null;
        }
    }

    public static void TrimMemory(bool aggressive)
    {
        var now = DateTime.UtcNow;
        if (!aggressive && (now - _lastSoftTrimUtc).TotalSeconds < 20.0)
            return;
        if (Interlocked.CompareExchange(ref _trimRunning, 1, 0) != 0)
            return;
        _lastSoftTrimUtc = now;

        _ = Task.Run(() =>
        {
            try
            {
                if (aggressive)
                {
                    GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                    GC.WaitForPendingFinalizers();
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                }
                else
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
                }

                SetProcessWorkingSetSizeEx(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1), 0);
            }
            catch { }
            finally
            {
                Volatile.Write(ref _trimRunning, 0);
            }
        });
    }
}
