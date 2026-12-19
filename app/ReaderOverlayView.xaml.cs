using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace Tomos;

public sealed partial class ReaderOverlayView : UserControl
{
    private readonly MainWindow _owner;

    public ReaderOverlayView(MainWindow owner)
    {
        _owner = owner;
        this.InitializeComponent();
    }

    public void EnsureEpubCanvasLoaded()
    {
        if (EpubScrollViewer is null)
            FindName(nameof(EpubScrollViewer));
    }

    public void EnsurePdfCanvasLoaded()
    {
        if (PdfReaderContainer is null)
            FindName(nameof(PdfReaderContainer));
    }

    public void EnsureMangaCanvasLoaded()
    {
        if (MangaReaderContainer is null)
            FindName(nameof(MangaReaderContainer));
    }

    public void EnsureDrawerLoaded()
    {
        if (ReaderDrawerBorder is null)
            FindName(nameof(ReaderDrawerBorder));
    }

    private void OnReaderBackClick(object sender, RoutedEventArgs e) => _owner.ReaderBackBtn_Click(sender, e);
    private void OnReaderDrawerToggleClick(object sender, RoutedEventArgs e) => _owner.ReaderDrawerToggle_Click(sender, e);
    private void OnReaderQuickBookmarkClick(object sender, RoutedEventArgs e) => _owner.ReaderQuickBookmarkBtn_Click(sender, e);
    private void OnReaderAppearanceClick(object sender, RoutedEventArgs e) => _owner.ReaderAppearanceBtn_Click(sender, e);
    private void OnReaderFullscreenClick(object sender, RoutedEventArgs e) => _owner.ReaderFullscreenBtn_Click(sender, e);
    private void OnEpubScrollViewChanged(object sender, ScrollViewerViewChangedEventArgs e) => _owner.EpubScrollViewer_ViewChanged(sender, e);
    private void OnPdfScrollViewChanged(object sender, ScrollViewerViewChangedEventArgs e) => _owner.PdfScrollViewer_ViewChanged(sender, e);
    private void OnMangaScrollViewChanged(object sender, ScrollViewerViewChangedEventArgs e) => _owner.MangaScrollViewer_ViewChanged(sender, e);
    private void OnVisualReaderPointerWheelChanged(object sender, PointerRoutedEventArgs e) => _owner.VisualReader_PointerWheelChanged(sender, e);
    private void OnMangaContainerPointerPressed(object sender, PointerRoutedEventArgs e) => _owner.MangaReaderContainer_PointerPressed(sender, e);
    private void OnReaderPrevClick(object sender, RoutedEventArgs e) => _owner.ReaderPrev_Click(sender, e);
    private void OnReaderNextClick(object sender, RoutedEventArgs e) => _owner.ReaderNext_Click(sender, e);
    private void OnReaderExportNotesClick(object sender, RoutedEventArgs e) => _owner.ReaderExportNotesBtn_Click(sender, e);
    private void OnCloseReaderDrawerClick(object sender, RoutedEventArgs e) => _owner.CloseReaderDrawer_Click(sender, e);
    private void OnBookSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs e) => _owner.BookSearchInput_QuerySubmitted(sender, e);
    private void OnReaderProgressSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e) => _owner.ReaderProgressSlider_ValueChanged(sender, e);
    private void OnReaderZoomOutClick(object sender, RoutedEventArgs e) => _owner.ReaderZoomOut_Click(sender, e);
    private void OnReaderZoomResetClick(object sender, RoutedEventArgs e) => _owner.ReaderZoomReset_Click(sender, e);
    private void OnReaderZoomInClick(object sender, RoutedEventArgs e) => _owner.ReaderZoomIn_Click(sender, e);
    private void OnReaderGoToClick(object sender, RoutedEventArgs e) => _owner.ReaderGoToBtn_Click(sender, e);
}
