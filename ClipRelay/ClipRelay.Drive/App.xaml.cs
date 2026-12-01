using System.Windows;

namespace ClipRelay.Drive
{
	/// <summary>
	/// Interaction logic for App.xaml
	/// </summary>
	public partial class App : Application
	{
		public App()
		{
			InitializeComponent();
#if DEBUG
			ShutdownMode = ShutdownMode.OnMainWindowClose;
#endif
		}
	}

}
