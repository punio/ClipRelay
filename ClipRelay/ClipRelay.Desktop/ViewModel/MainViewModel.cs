using System.IO;
using System.Net;
using System.Net.Http;
using System.Reactive.Disposables;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClipRelay.Desktop.Model;
using Reactive.Bindings;
using Reactive.Bindings.Extensions;

namespace ClipRelay.Desktop.ViewModel
{
	public sealed class MainViewModel : IDisposable
	{
		private readonly ILogger _logger;
		private readonly MainModel _mainModel;
		private readonly CompositeDisposable _disposables = new();
		private readonly CompositeDisposable _listItems;
		private readonly ReactivePropertySlim<bool> _hasClipboardContent;

		public ReactiveProperty<string?> StatusMessage { get; }
		public ReactivePropertySlim<IReadOnlyList<ClipboardListItem>> ClipboardItems { get; }
		public AsyncReactiveCommand RefreshCommand { get; }
		public AsyncReactiveCommand UploadCommand { get; }
		public AsyncReactiveCommand<ClipboardListItem?> DownloadCommand { get; }
		public AsyncReactiveCommand<ClipboardListItem?> CopyCommand { get; }
		public AsyncReactiveCommand<ClipboardListItem?> CopyPlainTextCommand { get; }

		public MainViewModel(MainModel model, ILogger<MainViewModel> logger)
		{
			_mainModel = model;
			_logger = logger;

			StatusMessage = new ReactiveProperty<string?>().AddTo(_disposables);
			ClipboardItems = new ReactivePropertySlim<IReadOnlyList<ClipboardListItem>>([]).AddTo(_disposables);
			_listItems = new CompositeDisposable().AddTo(_disposables);
			_hasClipboardContent = new ReactivePropertySlim<bool>(false).AddTo(_disposables);
			var canExecute = new ReactivePropertySlim<bool>(true).AddTo(_disposables);

			RefreshCommand = canExecute.ToAsyncReactiveCommand()
				.WithSubscribe(RefreshClipboardItemsAsync)
				.AddTo(_disposables);
			UploadCommand = _hasClipboardContent.ToAsyncReactiveCommand(canExecute)
				.WithSubscribe(UploadClipboardAsync)
				.AddTo(_disposables);
			DownloadCommand = canExecute.ToAsyncReactiveCommand<ClipboardListItem?>()
				.WithSubscribe(DownloadClipboardItemAsync)
				.AddTo(_disposables);
			CopyCommand = canExecute.ToAsyncReactiveCommand<ClipboardListItem?>()
				.WithSubscribe(item => CopyClipboardItemAsync(item, plainTextOnly: false))
				.AddTo(_disposables);
			CopyPlainTextCommand = canExecute.ToAsyncReactiveCommand<ClipboardListItem?>()
				.WithSubscribe(item => CopyClipboardItemAsync(item, plainTextOnly: true))
				.AddTo(_disposables);
			_logger.LogDebug("Main view model initialized.");
		}

		internal void RefreshClipboardAvailability()
		{
			_hasClipboardContent.Value = MainModel.HasClipboardContent();
		}

		public void Dispose()
		{
			_disposables.Dispose();
		}

		private async Task UploadClipboardAsync()
		{
			try
			{
				StatusMessage.Value = "アップロード中…";
				var items = await _mainModel.UploadClipboardAsync();
				if (items is null)
				{
					StatusMessage.Value = "クリップボードに送信できるテキストや画像がありません。";
					return;
				}
				ApplyClipboardItems(items);
				StatusMessage.Value = "アップロードしました。";
			}
			catch (Exception e) when (e is ExternalException or HttpRequestException or OperationCanceledException
				or InvalidOperationException or CryptographicException or UnauthorizedAccessException
				or IOException or FormatException or NotSupportedException or JsonException)
			{
				_logger.LogWarning(e, "Clipboard upload failed.");
				StatusMessage.Value = e switch
				{
					ExternalException => "クリップボードを読み取れませんでした。",
					HttpRequestException { StatusCode: { } statusCode } => $"アップロードに失敗しました (HTTP {(int)statusCode})。",
					OperationCanceledException => "アップロードがタイムアウトしました。",
					InvalidOperationException => e.Message,
					JsonException => "アップロードしましたが、一覧を読み取れませんでした。一覧を更新してください。",
					_ => "アップロードに失敗しました。"
				};
			}
		}

		private async Task RefreshClipboardItemsAsync()
		{
			try
			{
				StatusMessage.Value = "一覧を取得中…";
				var items = await _mainModel.GetClipboardItemsAsync();
				ApplyClipboardItems(items);
				StatusMessage.Value = items.Length == 0 ? "保存されているデータはありません。" : null;
			}
			catch (Exception e) when (e is HttpRequestException or OperationCanceledException or InvalidOperationException
				or CryptographicException or UnauthorizedAccessException or IOException or JsonException)
			{
				_logger.LogWarning(e, "Clipboard list refresh failed.");
				StatusMessage.Value = e switch
				{
					HttpRequestException { StatusCode: { } statusCode } => $"一覧の取得に失敗しました (HTTP {(int)statusCode})。",
					OperationCanceledException => "一覧の取得がタイムアウトしました。",
					InvalidOperationException => e.Message,
					JsonException => "一覧の応答を読み取れませんでした。",
					_ => "一覧の取得に失敗しました。"
				};
			}
		}

		private void ApplyClipboardItems(ClipboardItemSummary[] items)
		{
			var expandedIds = ClipboardItems.Value.Where(item => item.IsExpanded.Value)
				.Select(item => item.Summary.Id).ToHashSet(StringComparer.Ordinal);
			_listItems.Clear();
			ClipboardItems.Value = items.OrderByDescending(item => item.UploadedAt)
				.Select(item => CreateListItem(item, expandedIds.Contains(item.Id))).ToArray();
		}

		private ClipboardListItem CreateListItem(ClipboardItemSummary summary, bool isExpanded)
		{
			var item = new ClipboardListItem(summary, _mainModel.HasCachedItem(summary.Id), isExpanded).AddTo(_listItems);
			item.IsExpanded.Subscribe(_ => UpdatePreview(item)).AddTo(_listItems);
			return item;
		}

		private async Task DownloadClipboardItemAsync(ClipboardListItem? item)
		{
			if (item is null)
			{
				return;
			}

			try
			{
				StatusMessage.Value = "データを取得中…";
				await _mainModel.DownloadClipboardItemAsync(item.Summary);
				item.IsCached.Value = true;
				StatusMessage.Value = "ローカルに保存しました。";
				UpdatePreview(item);
			}
			catch (Exception e) when (e is ExternalException or HttpRequestException or OperationCanceledException
				or InvalidOperationException or CryptographicException or UnauthorizedAccessException
				or IOException or InvalidDataException or FormatException or DecoderFallbackException or NotSupportedException or JsonException)
			{
				_logger.LogWarning(e, "Clipboard item download failed. (ID: {ClipboardItemId})", item.Summary.Id);
				StatusMessage.Value = e switch
				{
					ExternalException => "クリップボードに書き込めませんでした。",
					FileNotFoundException or HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "データが見つかりません。一覧を更新してください。",
					HttpRequestException { StatusCode: { } statusCode } => $"データの取得に失敗しました (HTTP {(int)statusCode})。",
					OperationCanceledException => "データの取得がタイムアウトしました。",
					InvalidOperationException => e.Message,
					InvalidDataException or FormatException or DecoderFallbackException or NotSupportedException or JsonException => "取得したデータの形式を読み取れませんでした。",
					_ => "データの取得に失敗しました。"
				};
			}
		}

		private void UpdatePreview(ClipboardListItem item)
		{
			if (!item.IsExpanded.Value || !item.IsCached.Value)
			{
				item.Preview.Value = null;
				return;
			}

			try
			{
				item.Preview.Value = _mainModel.ReadPreview(item.Summary.Id);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException
				or ArgumentException or NotSupportedException or JsonException or InvalidOperationException or ExternalException)
			{
				_logger.LogWarning(e, "Could not preview cached clipboard item {ClipboardItemId}.", item.Summary.Id);
				item.Preview.Value = new ClipboardPreview("プレビューを表示できません。", null,
					item.Summary.DataType == ClipboardDataType.RichText, false);
				if (e is FileNotFoundException or DirectoryNotFoundException)
				{
					item.IsCached.Value = false;
					item.Preview.Value = null;
				}
			}
		}

		private async Task CopyClipboardItemAsync(ClipboardListItem? item, bool plainTextOnly)
		{
			if (item is null || !item.IsCached.Value)
			{
				return;
			}

			try
			{
				await _mainModel.CopyCachedItemAsync(item.Summary.Id, plainTextOnly);
				item.ShowCopyFeedback(plainTextOnly);
				StatusMessage.Value = null;
			}
			catch (Exception e) when (e is ExternalException or IOException or UnauthorizedAccessException or InvalidDataException
				or FormatException or ArgumentException or NotSupportedException or JsonException or InvalidOperationException)
			{
				_logger.LogWarning(e, "Could not copy cached clipboard item {ClipboardItemId}.", item.Summary.Id);
				StatusMessage.Value = "クリップボードにコピーできませんでした。";
				if (e is FileNotFoundException or DirectoryNotFoundException)
				{
					item.IsCached.Value = false;
					item.Preview.Value = null;
				}
			}
		}
	}
}
