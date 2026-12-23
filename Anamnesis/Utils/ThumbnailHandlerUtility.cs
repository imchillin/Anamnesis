// © Anamnesis.
// Licensed under the MIT license.

namespace Anamnesis.Utils;

using Anamnesis.Files;
using Anamnesis.Services;
using Microsoft.Win32;
using Serilog;
using System;
using System.IO;
using System.Text.Json;

using static Anamnesis.Memory.NativeFunctions;

/// <summary>
/// Utility for staging and registering the Windows Shell thumbnail handler for <c>.pose</c> files.
/// </summary>
public static class ThumbnailHandlerUtility
{
	private const string MODULE_FILENAME = "PoseFileCOMHandler.dll";
	private const string CLSID = "{3908774C-CD56-4E9B-9CE2-871A978652A6}";
	private const string CLASS_NAME = "PoseFileCOMHandler.JsonBase64ThumbHandler";
	private const string ASSEMBLY_NAME = "PoseFileCOMHandler, Version=1.0.0.0, Culture=neutral, PublicKeyToken=a8d30131506ef419";
	private const string RUNTIME_VERSION = "v4.0.30319";
	private const string THREADING_MODEL = "Both";

	private const string CLSID_REG_PATH = $@"CLSID\{CLSID}";
	private const string IMPLEMENTED_CATEGORIES_REG_PATH = $@"{CLSID_REG_PATH}\Implemented Categories\{{62C8FE65-4EBB-45e7-B440-6E39B2CDBF29}}";
	private const string INPROC_SERVER_REG_PATH = $@"{CLSID_REG_PATH}\InprocServer32";
	private const string INPROC_SERVER_VERSION_REG_PATH = $@"{INPROC_SERVER_REG_PATH}\1.0.0.0";
	private const string PROG_ID_REG_PATH = $@"{CLSID_REG_PATH}\ProgId";
	private const string FILE_EXTENSION_REG_PATH = ".pose";
	private const string SHELLEX_SUBKEY_REG_PATH = $@"{FILE_EXTENSION_REG_PATH}\ShellEx";
	private const string FILE_SHELLEX_REG_PATH = $@"{SHELLEX_SUBKEY_REG_PATH}\{{E357FCCD-A995-4576-B01F-234630154E96}}";

	private static readonly string s_moduleSourceDir = Path.Combine(AppContext.BaseDirectory, "Modules", "ThumbnailHandler");
	private static readonly string s_moduleDllPattern = MODULE_FILENAME[..^4] + "*.dll";

	/// <summary>
	/// Reads the persisted <see cref="Settings.EnablePoseThumbnails"/> preference directly from
	/// <c>Settings.json</c> without initializing <see cref="SettingsService"/> (safe for Velopack fast callbacks).
	/// Defaults to <see langword="true"/> when no settings file or property exists yet.
	/// </summary>
	/// <returns><see langword="true"/> if pose thumbnails should be installed; otherwise, <see langword="false"/>.</returns>
	public static bool IsEnabledInSettings()
	{
		try
		{
			if (!File.Exists(SettingsService.SettingsPath))
				return true;

			using FileStream stream = File.OpenRead(SettingsService.SettingsPath);
			using JsonDocument doc = JsonDocument.Parse(stream);
			return !doc.RootElement.TryGetProperty(nameof(Settings.EnablePoseThumbnails), out JsonElement prop)
				|| prop.ValueKind != JsonValueKind.False;
		}
		catch (Exception ex)
		{
			Log.Warning(ex, "[ThumbnailHandler] Failed to read EnablePoseThumbnails setting; defaulting to true.");
			return true;
		}
	}

	/// <summary>
	/// Checks whether the thumbnail handler is currently registered and its staged DLL exists on disk.
	/// </summary>
	/// <returns><see langword="true"/> if registered and present; otherwise, <see langword="false"/>.</returns>
	public static bool IsInstalled()
	{
		try
		{
			using RegistryKey? shellExKey = Registry.ClassesRoot.OpenSubKey(FILE_SHELLEX_REG_PATH);
			string? registeredClsid = shellExKey?.GetValue(null) as string;
			if (!string.Equals(registeredClsid, CLSID, StringComparison.OrdinalIgnoreCase))
				return false;

			using RegistryKey? inprocKey = Registry.ClassesRoot.OpenSubKey(INPROC_SERVER_REG_PATH);
			string? codeBase = inprocKey?.GetValue("CodeBase") as string;
			if (string.IsNullOrWhiteSpace(codeBase))
				return false;

			return Uri.TryCreate(codeBase, UriKind.Absolute, out Uri? uri) && uri.IsFile && File.Exists(uri.LocalPath);
		}
		catch (Exception ex)
		{
			Log.Warning(ex, "[ThumbnailHandler] Failed to query installation status.");
			return false;
		}
	}

	/// <summary>
	/// Stages the thumbnail handler DLL into <c>%AppData%</c> and registers its COM and ShellEx keys.
	/// </summary>
	/// <returns><see langword="true"/> if installation succeeded; otherwise, <see langword="false"/>.</returns>
	public static bool Install()
	{
		try
		{
			string targetDir = FileService.ParseToFilePath(FileService.ThumbnailHandlerDirectory);
			string stagedDllPath = FileService.StageFileToDirectory(s_moduleSourceDir, targetDir, MODULE_FILENAME);

			FileService.TryDeleteFiles(
				targetDir,
				s_moduleDllPattern,
				scheduleOnFailure: true,
				abortOnFailure: false,
				excludedPaths: [stagedDllPath]);

			string codeBase = new Uri(stagedDllPath).AbsoluteUri;

			using (RegistryKey keyClsid = Registry.ClassesRoot.CreateSubKey(CLSID_REG_PATH))
			using (RegistryKey keyImp = Registry.ClassesRoot.CreateSubKey(IMPLEMENTED_CATEGORIES_REG_PATH))
			using (RegistryKey keyInp = Registry.ClassesRoot.CreateSubKey(INPROC_SERVER_REG_PATH))
			using (RegistryKey keyInpVer = Registry.ClassesRoot.CreateSubKey(INPROC_SERVER_VERSION_REG_PATH))
			using (RegistryKey keyProgId = Registry.ClassesRoot.CreateSubKey(PROG_ID_REG_PATH))
			using (RegistryKey keyFileEx = Registry.ClassesRoot.CreateSubKey(FILE_SHELLEX_REG_PATH))
			{
				keyClsid.SetValue(null, "Pose File Thumbnail Handler");
				keyProgId.SetValue(null, CLASS_NAME);

				keyInp.SetValue(null, "mscoree.dll");
				keyInp.SetValue("ThreadingModel", THREADING_MODEL);
				keyInp.SetValue("Class", CLASS_NAME);
				keyInp.SetValue("Assembly", ASSEMBLY_NAME);
				keyInp.SetValue("RuntimeVersion", RUNTIME_VERSION);
				keyInp.SetValue("CodeBase", codeBase);

				keyInpVer.SetValue("Class", CLASS_NAME);
				keyInpVer.SetValue("Assembly", ASSEMBLY_NAME);
				keyInpVer.SetValue("RuntimeVersion", RUNTIME_VERSION);
				keyInpVer.SetValue("CodeBase", codeBase);

				keyFileEx.SetValue(null, CLSID.ToLowerInvariant());
			}

			SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
			Log.Information($"[ThumbnailHandler] Installed successfully from: {stagedDllPath}");
			return true;
		}
		catch (Exception ex)
		{
			Log.Error(ex, "[ThumbnailHandler] Failed to install thumbnail handler.");
			return false;
		}
	}

	/// <summary>
	/// Unregisters the thumbnail handler's COM and ShellEx keys and removes staged DLL files.
	/// </summary>
	/// <returns><see langword="true"/> if uninstallation succeeded; otherwise, <see langword="false"/>.</returns>
	public static bool Uninstall()
	{
		try
		{
			Registry.ClassesRoot.DeleteSubKeyTree(CLSID_REG_PATH, throwOnMissingSubKey: false);
			Registry.ClassesRoot.DeleteSubKeyTree(FILE_SHELLEX_REG_PATH, throwOnMissingSubKey: false);

			// Clean up empty ShellEx subkey if no other handlers remain under .pose\ShellEx
			using (RegistryKey? shellExKey = Registry.ClassesRoot.OpenSubKey(SHELLEX_SUBKEY_REG_PATH))
			{
				if (shellExKey != null && shellExKey.SubKeyCount == 0 && shellExKey.ValueCount == 0)
					Registry.ClassesRoot.DeleteSubKey(SHELLEX_SUBKEY_REG_PATH, throwOnMissingSubKey: false);
			}

			string targetDir = FileService.ParseToFilePath(FileService.ThumbnailHandlerDirectory);
			if (Directory.Exists(targetDir))
			{
				FileService.TryDeleteFiles(targetDir, s_moduleDllPattern, scheduleOnFailure: true, abortOnFailure: false);
				try
				{
					Directory.Delete(targetDir, recursive: false);
				}
				catch
				{
					// Directory may still contain locked files scheduled for deletion on reboot
				}
			}

			SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
			Log.Information("[ThumbnailHandler] Uninstalled successfully.");
			return true;
		}
		catch (Exception ex)
		{
			Log.Error(ex, "[ThumbnailHandler] Failed to uninstall thumbnail handler.");
			return false;
		}
	}
}
