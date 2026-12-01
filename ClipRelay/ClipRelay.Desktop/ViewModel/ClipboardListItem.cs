using System.Windows.Threading;
using ClipRelay.Desktop.Model;
using Reactive.Bindings;

namespace ClipRelay.Desktop.ViewModel
{
	public sealed class ClipboardListItem(ClipboardItemSummary summary, bool isCached, bool isExpanded) : IDisposable
	{
		private DispatcherTimer? _copyFeedbackTimer;

		public ClipboardItemSummary Summary { get; } = summary;
		public ReactivePropertySlim<bool> IsCached { get; } = new(isCached);
		public ReactivePropertySlim<bool> IsExpanded { get; } = new(isExpanded);
		public ReactivePropertySlim<ClipboardPreview?> Preview { get; } = new();
		public ReactivePropertySlim<ClipboardCopyFeedback> CopyFeedback { get; } = new();

		internal void ShowCopyFeedback(bool plainTextOnly)
		{
			if (_copyFeedbackTimer is null)
			{
				_copyFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
				_copyFeedbackTimer.Tick += OnCopyFeedbackElapsed;
			}

			_copyFeedbackTimer.Stop();
			CopyFeedback.Value = plainTextOnly ? ClipboardCopyFeedback.PlainText : ClipboardCopyFeedback.Original;
			_copyFeedbackTimer.Start();
		}

		private void OnCopyFeedbackElapsed(object? sender, EventArgs e)
		{
			_copyFeedbackTimer?.Stop();
			CopyFeedback.Value = ClipboardCopyFeedback.None;
		}

		public void Dispose()
		{
			if (_copyFeedbackTimer is not null)
			{
				_copyFeedbackTimer.Stop();
				_copyFeedbackTimer.Tick -= OnCopyFeedbackElapsed;
			}
			IsCached.Dispose();
			IsExpanded.Dispose();
			Preview.Dispose();
			CopyFeedback.Dispose();
		}
	}

	public enum ClipboardCopyFeedback
	{
		None,
		Original,
		PlainText
	}
}
