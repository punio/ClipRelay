using System.ComponentModel;
using System.Windows;
using ClipRelay.Desktop.View;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace ClipRelay.Drive.View
{
	public partial class TrayWindow : Window
	{
		private readonly Func<MainWindow> _createMainWindow;
		private MainWindow? _mainWindow;

		public TrayWindow(Func<MainWindow> createMainWindow)
		{
			_createMainWindow = createMainWindow;
			InitializeComponent();
			SystemThemeWatcher.Watch(this, WindowBackdropType.None);
		}

		protected override void OnClosing(CancelEventArgs e)
		{
			base.OnClosing(e);
			if (!e.Cancel && IsLoaded)
			{
				SystemThemeWatcher.UnWatch(this);
			}
		}

		protected override void OnClosed(EventArgs e)
		{
			TrayIcon.Dispose();
			base.OnClosed(e);
		}

		private void OnLoaded(object sender, RoutedEventArgs e)
		{
			if (!TrayIcon.IsRegistered)
			{
				TrayIcon.Register();
			}
			Hide();
		}

		private void OnShowMainWindow(object sender, RoutedEventArgs e)
		{
			if (_mainWindow == null)
			{
				_mainWindow = _createMainWindow();
				_mainWindow.Closed += (_, _) => _mainWindow = null;
			}

			if (_mainWindow.WindowState == WindowState.Minimized)
			{
				_mainWindow.WindowState = WindowState.Normal;
			}

			_mainWindow.Show();
			_mainWindow.Activate();
		}

		private void OnExit(object sender, RoutedEventArgs e)
		{
			Application.Current.Shutdown();
		}
	}
}
