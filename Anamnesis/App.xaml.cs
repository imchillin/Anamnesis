// © Anamnesis.
// Licensed under the MIT license.

namespace Anamnesis;

using Anamnesis.Memory;
using Anamnesis.Services;
using Anamnesis.Utils;
using Anamnesis.Windows;
using Serilog;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Velopack;
using Velopack.Locators;
using XivToolsWpf;
using Application = System.Windows.Application;

/// <summary>
/// Interaction logic for App.xaml.
/// </summary>
public partial class App : Application
{
	public static readonly ServiceManager Services = new();

	protected override void OnStartup(StartupEventArgs e)
	{
		AppDomain.CurrentDomain.UnhandledException += this.CurrentDomain_UnhandledException;
		this.Dispatcher.UnhandledException += this.DispatcherOnUnhandledException;
		Application.Current.DispatcherUnhandledException += this.CurrentOnDispatcherUnhandledException;
		TaskScheduler.UnobservedTaskException += this.TaskSchedulerOnUnobservedTaskException;

		uint timeBeginResult = NativeFunctions.TimeBeginPeriod(1);
		if (timeBeginResult != NativeFunctions.TIMERR_NOERROR)
		{
#if DEBUG
			System.Diagnostics.Debug.WriteLine($"TimeBeginPeriod failed with result: 0x{timeBeginResult:X}");
#else
			System.Console.WriteLine($"TimeBeginPeriod failed with result: 0x{timeBeginResult:X}");
#endif
		}

		base.OnStartup(e);

		this.MainWindow = new SplashWindow();
		this.MainWindow.Show();

		Task.Run(this.Start);
	}

	protected override void OnExit(ExitEventArgs e)
	{
		// NOTE: A dispatcher frame is used to keep the application alive until all services have been shutdown.
		// This is necessary to allow all services to clean up properly before the application exits.
		var frame = new DispatcherFrame();
		_ = Task.Run(async () =>
		{
			try
			{
				await ServiceManager.ShutdownServices();
				Log.Information("Shutdown complete. Exiting.");
				Log.CloseAndFlush();
			}
			catch (Exception ex)
			{
				Log.Fatal(ex, "Error during service shutdown.");
			}
			finally
			{
				uint timeEndResult = NativeFunctions.TimeEndPeriod(1);
				if (timeEndResult != NativeFunctions.TIMERR_NOERROR)
				{
#if DEBUG
					System.Diagnostics.Debug.WriteLine($"TimeBeginPeriod failed with result: 0x{timeEndResult:X}");
#else
					System.Console.WriteLine($"TimeBeginPeriod failed with result: 0x{timeEndResult:X}");
#endif
				}

				frame.Continue = false;
			}
		});
		Dispatcher.PushFrame(frame);

		base.OnExit(e);
	}

#pragma warning disable IDE0060
	[STAThread]
	private static void Main(string[] args)
	{
		try
		{
			VelopackApp.Build()
				.OnAfterInstallFastCallback(_ =>
				{
					if (ThumbnailHandlerUtility.IsEnabledInSettings())
						ThumbnailHandlerUtility.Install();
				})
				.OnAfterUpdateFastCallback(_ =>
				{
					if (ThumbnailHandlerUtility.IsEnabledInSettings())
						ThumbnailHandlerUtility.Install();
				})
				.OnBeforeUninstallFastCallback(_ => ThumbnailHandlerUtility.Uninstall())
				.Run();

			if (VelopackLocator.Current != null)
			{
				SemanticVersion? appVersion = VelopackLocator.Current.CurrentlyInstalledVersion;
				if (appVersion != null)
				{
					VersionInfo.ApplicationVersion = appVersion.Version;
				}
			}
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"Velopack failed to start: {ex.Message}");
		}

		App app = new();
		app.InitializeComponent();
		app.Run();
	}
#pragma warning restore IDE0060

	private static void CheckWorkingDirectory()
	{
		string name = Process.GetCurrentProcess().ProcessName;

		string currentDir = Directory.GetCurrentDirectory();
		Log.Information($"Check Working Directory: \"{currentDir}\" for executable: {name}");

		if (!File.Exists($"{currentDir}/{name}.exe"))
		{
			string? currentPath = AppContext.BaseDirectory;

			if (string.IsNullOrEmpty(currentPath))
				throw new Exception($"Failed to get current path");

			string? newDir = Path.GetDirectoryName(currentPath);

			if (string.IsNullOrEmpty(newDir))
				throw new Exception($"Failed to get current directory");

			currentDir = Path.GetFullPath(newDir);

			if (!File.Exists($"{currentDir}/{name}.exe"))
				throw new Exception($"Incorrect new working directory: {currentDir}");

			Directory.SetCurrentDirectory(currentDir);
			Log.Information($"Set Working Directory: \"{currentDir}\"");
		}
	}

	private static void CheckForProcesses()
	{
		string name = Process.GetCurrentProcess().ProcessName;
		Process[] processes = Process.GetProcessesByName(name);

		if (processes.Length < 1)
			throw new Exception($"Unable to locate {name} process.");

		if (processes.Length > 1)
		{
			throw new Exception($"Multiple {name} processes found. Please close all other instances.");
		}
	}

	private void TaskSchedulerOnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
	{
		if (e.Exception == null)
			return;

		Log.Fatal(e.Exception, e.Exception.Message);
	}

	private void CurrentOnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
	{
		Log.Fatal(e.Exception, e.Exception.Message);
	}

	private void DispatcherOnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
	{
		Log.Fatal(e.Exception, e.Exception.Message);
	}

	private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
	{
		if (e.ExceptionObject is not Exception ex)
			return;

		Log.Fatal(ex, ex.Message);
	}

	private async Task Start()
	{
		var sw = new Stopwatch();
		sw.Start();

		try
		{
			_ = Task.Run(this.PerformanceWatcher);
			_ = Task.Run(this.MemoryWatcher);

			LogService.CreateLog();

			CheckWorkingDirectory();
			CheckForProcesses();

			await ServiceManager.InitializeServices();

			SettingsService.ApplyTheme();

			await Dispatch.MainThread();

			// Wait for any child windows to close.
			bool wait = true;
			while (wait)
			{
				wait = false;

				foreach (Window window in this.Windows)
				{
					if (window.Owner == this.MainWindow)
					{
						wait = true;
						await Task.Delay(500);
					}
				}
			}

			await Dispatch.MainThread();

			Window oldwindow = this.MainWindow;

			Stopwatch sw2 = new();
			sw2.Start();

			this.MainWindow = new Anamnesis.GUI.MainWindow();
			this.MainWindow.Show();
			Log.Information($"Took {sw2.ElapsedMilliseconds}ms to show window");

			oldwindow.Close();
		}
		catch (Exception ex)
		{
			Log.Warning(ex, "Failed to start application");
			ErrorDialog.ShowError(ExceptionDispatchInfo.Capture(ex), true);
		}

		sw.Stop();
		Log.Information($"Started application in {sw.ElapsedMilliseconds}ms");
	}

	private async Task PerformanceWatcher()
	{
		var sw = new Stopwatch();
		while (this._contentLoaded)
		{
			await Task.Delay(500);

			sw.Restart();
			await Dispatch.MainThread();
			await Task.Delay(16);
			await Dispatch.MainThread();
			long ms = sw.ElapsedMilliseconds;

			if (ms > 50)
			{
				Log.Warning($"UI thread took {ms}ms to tick");
			}
		}
	}

	private async Task MemoryWatcher()
	{
		Process proc = Process.GetCurrentProcess();

		while (this._contentLoaded)
		{
			await Task.Delay(60000);
			Log.Information($"{proc.PrivateMemorySize64 / 1024 / 1024}Mb memory In use.");
		}
	}
}
