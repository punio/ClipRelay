using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ClipRelay.Desktop.ViewModel;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace ClipRelay.Desktop.View
{
	/// <summary>
	/// Interaction logic for MainWindow.xaml
	/// </summary>
	public partial class MainWindow : FluentWindow
	{
		private const int ClipboardUpdateMessage = 0x031D;
		private readonly MainViewModel _mainViewModel;
		private readonly HwndSourceHook _clipboardHook;
		private HwndSource? _clipboardSource;

		public MainWindow(MainViewModel mainViewModel)
		{
			_mainViewModel = mainViewModel;
			_clipboardHook = OnWindowMessage;
			InitializeComponent();
			DataContext = mainViewModel;
			SystemThemeWatcher.Watch(this, WindowBackdropType.None);
		}

		protected override void OnSourceInitialized(EventArgs e)
		{
			base.OnSourceInitialized(e);
			WindowBackgroundManager.UpdateBackground(this, ApplicationThemeManager.GetAppTheme(), WindowBackdropType);
			if (PresentationSource.FromVisual(this) is HwndSource source && AddClipboardFormatListener(source.Handle))
			{
				_clipboardSource = source;
				source.AddHook(_clipboardHook);
			}
			_mainViewModel.RefreshClipboardAvailability();
		}

		protected override void OnActivated(EventArgs e)
		{
			base.OnActivated(e);
			_mainViewModel.RefreshClipboardAvailability();
		}

		protected override void OnClosing(CancelEventArgs e)
		{
			base.OnClosing(e);
			if (e.Cancel)
			{
				return;
			}

			if (_clipboardSource is { } source)
			{
				RemoveClipboardFormatListener(source.Handle);
				source.RemoveHook(_clipboardHook);
				_clipboardSource = null;
			}

			if (IsLoaded)
			{
				SystemThemeWatcher.UnWatch(this);
			}
		}

		private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
		{
			if (message == ClipboardUpdateMessage)
			{
				_mainViewModel.RefreshClipboardAvailability();
				handled = true;
			}
			return IntPtr.Zero;
		}

		[DllImport("user32.dll", ExactSpelling = true)]
		[return: MarshalAs(UnmanagedType.Bool)]
		private static extern bool AddClipboardFormatListener(IntPtr hwnd);

		[DllImport("user32.dll", ExactSpelling = true)]
		[return: MarshalAs(UnmanagedType.Bool)]
		private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
	}
}
