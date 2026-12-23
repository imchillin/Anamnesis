// © Anamnesis.
// Licensed under the MIT license.

namespace Anamnesis.Files;

using Anamnesis;
using Anamnesis.Core;
using Anamnesis.GUI.Dialogs;
using Anamnesis.GUI.Views;
using Anamnesis.Services;
using Anamnesis.Utils;
using Microsoft.Win32;
using Serilog;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Formats.Tar;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static Anamnesis.Memory.NativeFunctions;

public struct OpenResult
{
	public FileBase? File;
	public FileInfo? Path;

	public readonly DirectoryInfo? Directory => this.Path?.Directory;
}

public struct SaveResult
{
	public FileInfo? Path;

	public readonly DirectoryInfo? Directory => this.Path?.Directory;
}

// TODO: Move this file to Services folder.
public class FileService : ServiceBase<FileService>
{
	public static readonly string StoreDirectory = "%AppData%/Anamnesis/";
	public static readonly string StandardLibDirectory = "%AppData%/Anamnesis/StandardLibrary/";
	public static readonly string RemoteControllerDirectory = "%AppData%/Anamnesis/Modules/Controller/";
	public static readonly string LegacyLibDirectory = "%AppData%/Anamnesis/StandardPoses/";
	public static readonly string CacheDirectory = "%AppData%/Anamnesis/RemoteCache/";
	public static readonly string ThumbnailHandlerDirectory = "%AppData%/Anamnesis/Modules/ThumbnailHandler/";

	private static readonly Dictionary<Type, string> s_typeNameLookup = [];
	private static readonly Dictionary<Type, FileFilter> s_fileTypeFilterLookup = [];

	private static Shortcut? s_desktop;
	private static CachedShortcut? s_defaultPoseDirectory;
	private static CachedShortcut? s_defaultCharacterDirectory;
	private static CachedShortcut? s_defaultCameraDirectory;
	private static CachedShortcut? s_defaultSceneDirectory;
	private static Shortcut? s_standardPoseDirectory;
	private static Shortcut? s_standardAppearancesDirectory;
	private static Shortcut? s_cmToolPoseSaveDir;
	private static Shortcut? s_cmToolAppearanceSaveDir;
	private static Shortcut? s_ffxivDatCharacterDirectory;

	public static Shortcut Desktop => s_desktop ??= new(
		new DirectoryInfo(ParseToFilePath("%Desktop%")),
		"Shortcuts/Desktop.png",
		"Shortcut_Desktop");

	public static Shortcut DefaultPoseDirectory => GetCachedShortcut(
		ref s_defaultPoseDirectory,
		SettingsService.Current.DefaultPoseDirectory,
		"Shortcuts/Anamnesis.png",
		"Shortcut_AnamnesisPose");

	public static Shortcut DefaultCharacterDirectory => GetCachedShortcut(
		ref s_defaultCharacterDirectory,
		SettingsService.Current.DefaultCharacterDirectory,
		"Shortcuts/Anamnesis.png",
		"Shortcut_AnamnesisCharacter");

	public static Shortcut DefaultCameraDirectory => GetCachedShortcut(
		ref s_defaultCameraDirectory,
		SettingsService.Current.DefaultCameraShotDirectory,
		"Shortcuts/Anamnesis.png",
		"Shortcut_AnamnesisCamera");

	public static Shortcut DefaultSceneDirectory => GetCachedShortcut(
		ref s_defaultSceneDirectory,
		SettingsService.Current.DefaultSceneDirectory,
		"Shortcuts/Anamnesis.png",
		"Shortcut_AnamnesisScenes");

	public static Shortcut StandardPoseDirectory => s_standardPoseDirectory ??= new(
		new DirectoryInfo(ParseToFilePath($"{StandardLibDirectory}Poses/")),
		"Shortcuts/AnamnesisBuiltIn.png",
		"Shortcut_BuiltInPose");

	public static Shortcut StandardAppearancesDirectory => s_standardAppearancesDirectory ??= new(
		new DirectoryInfo(ParseToFilePath($"{StandardLibDirectory}Appearances/")),
		"Shortcuts/AnamnesisBuiltIn.png",
		"Shortcut_BuiltInAppearances");

	public static Shortcut CMToolPoseSaveDir => s_cmToolPoseSaveDir ??= new(
		new DirectoryInfo(ParseToFilePath("%MyDocuments%/CMTool/Matrix Saves/")),
		"Shortcuts/cmtool.png",
		"Shortcut_CMToolPose");

	public static Shortcut CMToolAppearanceSaveDir => s_cmToolAppearanceSaveDir ??= new(
		new DirectoryInfo(ParseToFilePath("%MyDocuments%/CMTool/")),
		"Shortcuts/cmtool.png",
		"Shortcut_CMToolPose");

	public static Shortcut FFxivDatCharacterDirectory => s_ffxivDatCharacterDirectory ??= new(
		new DirectoryInfo(ParseToFilePath("%MyDocuments%/My Games/FINAL FANTASY XIV - A Realm Reborn/")),
		"Shortcuts/ffxiv.png",
		"Shortcut_FfxivAppearance");

	/// <summary>
	/// Replaces special folders (%ApplicationData%) with the actual path.
	/// </summary>
	public static string ParseToFilePath(string path)
	{
		foreach (Environment.SpecialFolder? specialFolder in Enum.GetValues<Environment.SpecialFolder>().Select(v => (Environment.SpecialFolder?)v))
		{
			if (specialFolder == null)
				continue;

			path = path.Replace($"%{specialFolder}%", Environment.GetFolderPath((Environment.SpecialFolder)specialFolder));
		}

		// Special case for "AppData" instead of "ApplicationData"
		path = path.Replace("%AppData%", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
		path = path.Replace("%InstallDir%", Directory.GetCurrentDirectory());
		path = path.Replace('/', '\\');
		return path;
	}

	/// <summary>
	/// Replaces special fodler paths with special fodler notation (%appdata%).
	/// </summary>
	public static string ParseFromFilePath(string path)
	{
		// Special case for "AppData" instead of "ApplicationData"
		path = path.Replace(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), $"%AppData%");

		foreach (Environment.SpecialFolder? specialFolder in Enum.GetValues<Environment.SpecialFolder>().Select(v => (Environment.SpecialFolder?)v))
		{
			if (specialFolder == null)
				continue;

			string specialPath = Environment.GetFolderPath((Environment.SpecialFolder)specialFolder);

			if (string.IsNullOrEmpty(specialPath))
				continue;

			path = path.Replace(specialPath, $"%{specialFolder}%");
		}

		path = path.Replace('\\', '/');
		return path;
	}

	public static void OpenDirectory(string path)
	{
		string dir = FileService.ParseToFilePath(path);
		Process.Start(Environment.GetEnvironmentVariable("WINDIR") + @"\explorer.exe", $"\"{dir}\"");
	}

	public static async Task<OpenResult> Open(DirectoryInfo? defaultDirectory, Shortcut[] shortcuts, Type[] fileTypes)
	{
		OpenResult result = default;

		try
		{
			bool useExplorerBrowser = SettingsService.Current.UseWindowsExplorer;

			if (!useExplorerBrowser)
			{
				List<FileFilter> filters = ToFileFilters(fileTypes);
				var browser = new FileBrowserView(shortcuts, filters, defaultDirectory, null, FileBrowserView.Modes.Load);
				await ViewService.ShowDrawer(browser);

				while (browser.IsOpen)
					await Task.Delay(10);

				result.Path = browser.FinalSelection as FileInfo;
				useExplorerBrowser = browser.UseFileBrowser;
			}

			if (useExplorerBrowser)
			{
				result.Path = await App.Current.Dispatcher.InvokeAsync<FileInfo?>(() =>
				{
					var dlg = new OpenFileDialog();

					if (defaultDirectory == null)
					{
						Shortcut? defaultShortcut = null;
						foreach (Shortcut shortcut in shortcuts)
						{
							if (defaultDirectory == null && shortcut.Directory.Exists && defaultShortcut == null)
							{
								defaultDirectory = shortcut.Directory;
							}
						}
					}

					if (defaultDirectory != null)
						dlg.InitialDirectory = defaultDirectory.FullName;

					if (!Directory.Exists(dlg.InitialDirectory))
					{
						Log.Warning($"Initial directory of open dialog is invalid: {dlg.InitialDirectory}");
						dlg.InitialDirectory = null;
					}

					foreach (Shortcut? shortcut in shortcuts)
					{
						dlg.CustomPlaces.Add(new FileDialogCustomPlace(ParseToFilePath(shortcut.Path)));
					}

					dlg.Filter = ToAnyFilter(fileTypes);

					bool? result = dlg.ShowDialog();

					if (result != true)
						return null;

					return new FileInfo(dlg.FileName);
				});
			}

			if (result.Path == null)
				return result;

			result.File = Load(result.Path, fileTypes);
			return result;
		}
		catch (Exception ex)
		{
			Log.Error(ex, "Failed to open file");
		}

		return result;
	}

	public static FileBase? Load(FileInfo info, Type fileType)
	{
		string extension = Path.GetExtension(info.FullName);

		try
		{
			if (Activator.CreateInstance(fileType) is not FileBase file)
				throw new Exception($"Failed to create instance of file type: {fileType}");

			using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
			return file.Deserialize(stream);
		}
		catch (Exception ex)
		{
			Log.Verbose(ex, $"Attempted to deserialize file: {info} as type: {fileType} failed.");
			throw;
		}
	}

	public static FileBase? Load(FileInfo info, Type[] fileTypes)
	{
		string extension = Path.GetExtension(info.FullName);

		Exception? lastException = null;
		foreach (Type fileType in fileTypes)
		{
			FileFilter filter = GetFileTypeFilter(fileType);

			if (filter.Extension == extension)
			{
				try
				{
					if (Activator.CreateInstance(fileType) is not FileBase file)
						throw new Exception($"Failed to create instance of file type: {fileType}");

					using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
					return file.Deserialize(stream);
				}
				catch (Exception ex)
				{
					Log.Verbose(ex, $"Attempted to deserialize file: {info} as type: {fileType} failed.");
					lastException = ex;
				}
			}
		}

		if (lastException != null)
			throw lastException;

		throw new Exception($"Unrecognised file: {info}");
	}

	public static async Task<SaveResult> Save<T>(DirectoryInfo? defaultDirectory, params Shortcut[] directories)
		where T : FileBase
	{
		SaveResult result = default;
		////result.Path = defaultPath;

		string ext = GetFileTypeFilter(typeof(T)).Extension;

		try
		{
			bool useExplorerBrowser = SettingsService.Current.UseWindowsExplorer;

			string typeName = GetFileTypeName(typeof(T));

			if (!useExplorerBrowser)
			{
				var filters = new List<FileFilter>()
				{
					GetFileTypeFilter(typeof(T)),
				};

				var browser = new FileBrowserView(directories, filters, defaultDirectory, typeName, FileBrowserView.Modes.Save);
				await ViewService.ShowDrawer(browser);

				while (browser.IsOpen)
					await Task.Delay(10);

				result.Path = browser.FinalSelection as FileInfo;
				useExplorerBrowser = browser.UseFileBrowser;
			}

			if (useExplorerBrowser)
			{
				result.Path = await App.Current.Dispatcher.InvokeAsync<FileInfo?>(() =>
				{
					var dlg = new SaveFileDialog
					{
						Filter = ToFilter(typeof(T)),
						InitialDirectory = defaultDirectory?.FullName ?? string.Empty,
					};

					if (!Directory.Exists(dlg.InitialDirectory))
					{
						Log.Warning($"Initial directory of save dialog is invalid: {dlg.InitialDirectory}");
						dlg.InitialDirectory = null;
					}

					bool? dlgResult = dlg.ShowDialog();

					if (dlgResult != true)
						return null;

					return new FileInfo(dlg.FileName);
				});
			}

			if (result.Path == null)
				return result;

			if (result.Path.Exists)
			{
				string fileName = Path.GetFileNameWithoutExtension(result.Path.FullName);
				bool? overwrite = await GenericDialog.ShowAsync(LocalizationService.GetStringFormatted("FileBrowser_ReplaceMessage", fileName), LocalizationService.GetString("FileBrowser_ReplaceTitle"), MessageBoxButton.YesNo);
				if (overwrite != true)
				{
					return await Save<T>(defaultDirectory, directories);
				}
			}

			DirectoryInfo? dir = result.Path.Directory ?? throw new Exception("No directory in save path");
			if (!dir.Exists)
			{
				dir.Create();
			}
		}
		catch (Exception ex)
		{
			Log.Error(ex, "Failed to save file");
		}

		return result;
	}

	/// <summary>
	/// Caches remote file, returns path to file if successful or file exists or original url if unsuccessful. Allows to custom file names to avoid overwrite.
	/// </summary>
	public static async Task<string> CacheRemoteFile(string url, string? filePath)
	{
		string cacheDir = ParseToFilePath(CacheDirectory);

		if (!Directory.Exists(cacheDir))
		{
			Directory.CreateDirectory(cacheDir);
		}

		var uri = new Uri(url);

		string localFile;

		if (filePath != null)
		{
			localFile = cacheDir + filePath;

			string? directoryName = Path.GetDirectoryName(localFile);
			if (directoryName != null && !Directory.Exists(directoryName))
			{
				Directory.CreateDirectory(directoryName);
			}
		}
		else
		{
			localFile = cacheDir + uri.Segments[^1];
		}

		if (!File.Exists(localFile))
		{
			try
			{
				using HttpClient client = new();
				HttpResponseMessage result = await client.GetAsync(url);

				if (!result.IsSuccessStatusCode)
				{
					Log.Verbose($"Failed to cache data from url: {url}. Status code: {result.StatusCode}");
					return url;
				}

				Stream responseStream = await result.Content.ReadAsStreamAsync();

				using var fileStream = new FileStream(localFile, FileMode.Create, FileAccess.Write);
				responseStream.CopyTo(fileStream);

				Log.Verbose($"Cached remote file: {url}. {fileStream.Position} bytes.");
			}
			catch (Exception ex)
			{
				throw new Exception($"Failed to cache data from url: {url}", ex);
			}
		}

		return localFile;
	}

	/// <summary>
	/// Caches remote image, returns path to image if successful or image exists or original url if unsuccessful.
	/// Generates name based on hash of original url to avoid overwriting of images with same name.
	/// </summary>
	public static async Task<string> CacheRemoteImage(string url)
	{
		Uri uri = new(url);
		string imagePath = "ImageCache/" + HashUtility.GetHashString(url) + Path.GetExtension(uri.Segments[^1]);

		return await CacheRemoteFile(url, imagePath);
	}

	/// <summary>
	/// Verifies the integrity of an image file.
	/// </summary>
	/// <param name="path">The Path to the Image to be tested.</param>
	/// <returns>true if the image is Valid. false if not.</returns>
	public static async Task<bool> VerifyImageIntegrity(string path)
	{
		if (!File.Exists(path))
		{
			return false;
		}

		try
		{
			byte[] imageData = await File.ReadAllBytesAsync(path);
			using var ms = new MemoryStream(imageData);

			// 'validateImageData' will ensure the image data is properly validated.
			using var img = Image.FromStream(ms, useEmbeddedColorManagement: false, validateImageData: true);

			return true;
		}
		catch
		{
			// If an exception is thrown, the file is either not an image or is corrupted.
			return false;
		}
	}

	/// <summary>
	/// Recursively sets the attributes of all files and sub-directories in the directory to FileAttributes.Normal.
	/// </summary>
	/// <param name="directory">The directory to process.</param>
	public static void SetAttributesNormal(DirectoryInfo directory)
	{
		directory.Attributes = FileAttributes.Normal;

		foreach (var subDirectory in directory.GetDirectories())
		{
			SetAttributesNormal(subDirectory);
		}

		foreach (var file in directory.GetFiles())
		{
			file.Attributes = FileAttributes.Normal;
		}
	}

	/// <summary>
	/// Schedules the target file for deletion on the next OS reboot if not already scheduled.
	/// </summary>
	/// <param name="filePath">
	/// The full path to the file to be deleted. The file must exist at the time of scheduling, but it does not need to exist at the time of reboot for the deletion to occur.
	/// </param>
	/// <param name="logActions">
	/// If true, the method will log its actions.
	/// </param>
	public static void ScheduleFileForDeletion(string filePath, bool logActions = false)
	{
		const string RegValueName = "PendingFileRenameOperations";

		if (!File.Exists(filePath))
			return;

		try
		{
			string regKeyPath = string.Join("\\", "SYSTEM", "CurrentControlSet", "Control", "Session Manager");
			string longPath = Path.GetFullPath(filePath);
			string ntPath = longPath.StartsWith(@"\??\") ? longPath : @"\??\" + longPath;

			using var key = Registry.LocalMachine.OpenSubKey(regKeyPath, writable: false);
			if (key == null)
			{
				if (logActions)
					Log.Error("Could not open registry key for pending file rename operations.");

				return;
			}

			var existing = key?.GetValue(RegValueName) as string[] ?? [];
			bool alreadyScheduled = false;
			for (int i = 0; i < existing.Length; i += 2)
			{
				if (existing[i].EndsWith(ntPath, StringComparison.OrdinalIgnoreCase))
				{
					alreadyScheduled = true;
					break;
				}
			}

			if (!alreadyScheduled)
			{
				MoveFileEx(longPath, null, (uint)MoveFileFlag.MOVEFILE_DELAY_UNTIL_REBOOT);
				if (logActions)
					Log.Information($"Scheduled file for deletion on next OS reboot: {filePath}");
			}
			else
			{
				if (logActions)
					Log.Verbose($"File already scheduled for deletion, skipping scheduling: {filePath}");
			}
		}
		catch (UnauthorizedAccessException)
		{
			if (logActions)
				Log.Warning($"Access denied when trying to schedule file for deletion: {filePath}.");
		}
		catch (Exception ex)
		{
			if (logActions)
				Log.Warning($"Failed to schedule file for deletion: {filePath} ({ex.GetType().Name})");
		}
	}

	/// <summary>
	/// Attempts to delete the target file.
	/// </summary>
	/// <param name="filePath">
	/// The full path to the file to be deleted.
	/// </param>
	/// <param name="scheduleOnFailure">
	/// If true, the method will attempt to schedule the file for
	/// deletion on the next OS reboot if the immediate deletion fails.
	/// </param>
	/// <param name="logActions">
	/// If true, the method will log its actions.
	/// </param>
	/// <returns>
	/// True if the file was immediately deleted; false otherwise.
	/// </returns>
	public static bool TryDeleteFile(string filePath, bool scheduleOnFailure = false, bool logActions = false)
	{
		try
		{
			if (File.Exists(filePath))
			{
				File.Delete(filePath);
				if (logActions)
					Log.Information($"Deleted file: {filePath}");

				return true;
			}
		}
		catch (Exception ex)
		{
			if (logActions)
				Log.Warning($"Failed to delete file: {filePath} ({ex.GetType().Name})");

			if (scheduleOnFailure)
			{
				ScheduleFileForDeletion(filePath);
				if (logActions)
					Log.Information($"Scheduled file for deletion on next OS reboot: {filePath}");
			}
		}

		return false;
	}

	/// <summary>
	/// Attempts to delete all immediate files in the specified directory that match the given search pattern.
	/// </summary>
	/// <param name="directory">
	/// The directory search space for file deletion.
	/// </param>
	/// <param name="pattern">
	/// The filename search pattern for file deletion.
	/// </param>
	/// <param name="scheduleOnFailure">
	/// If true, the method will attempt to schedule the file for
	/// deletion on the next OS reboot if the immediate deletion fails.
	/// </param>
	/// <param name="logActions">
	/// If true, the method will log its actions.
	/// </param>
	/// <param name="abortOnFailure">
	/// If true and a file fails to be deleted, the method will abort the deletion process.
	/// </param>
	/// <param name="excludedPaths">
	/// Optional collection of file paths to skip during deletion.
	/// </param>
	/// <returns>
	/// Returns the number of deleted files. Scheduled files are not counted as deleted.
	/// </returns>
	public static int TryDeleteFiles(
		string directory,
		string pattern,
		bool scheduleOnFailure = false,
		bool logActions = false,
		bool abortOnFailure = true,
		IEnumerable<string>? excludedPaths = null)
	{
		HashSet<string>? excluded = excludedPaths != null
			? new HashSet<string>(excludedPaths.Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase)
			: null;

		int deleted = 0;
		foreach (var file in Directory.EnumerateFiles(directory, pattern))
		{
			if (excluded != null && excluded.Contains(Path.GetFullPath(file)))
				continue;

			try
			{
				if (TryDeleteFile(file, scheduleOnFailure, logActions))
				{
					deleted++;
				}
			}
			catch (Exception)
			{
				if (abortOnFailure)
					break;
			}
		}

		return deleted;
	}

	/// <summary>
	/// Stages a file from <paramref name="sourceDir"/> into <paramref name="targetDir"/>,
	/// reusing an existing staged copy if its SHA-256 hash matches, or falling back to a
	/// uniquely suffixed filename if the destination file is locked by another process.
	/// </summary>
	/// <param name="sourceDir">The directory containing the source file.</param>
	/// <param name="targetDir">The directory to stage the file into.</param>
	/// <param name="fileName">The filename to stage.</param>
	/// <param name="logActions">If true, logs staging and reuse actions.</param>
	/// <returns>The full path to the staged file.</returns>
	public static string StageFileToDirectory(string sourceDir, string targetDir, string fileName, bool logActions = false)
	{
		string sourcePath = Path.Combine(sourceDir, fileName);
		if (!File.Exists(sourcePath))
		{
			throw new FileNotFoundException(
				$"Required module '{fileName}' was not found at '{sourcePath}'. If you use antivirus software, it may have quarantined this file.",
				sourcePath);
		}

		Directory.CreateDirectory(targetDir);

		string currentHash = ComputeFileHash(sourcePath);
		string nameNoExt = Path.GetFileNameWithoutExtension(fileName);
		string ext = Path.GetExtension(fileName);

		foreach (string filePath in Directory.EnumerateFiles(targetDir, $"{nameNoExt}*{ext}"))
		{
			if (FileMatchesHash(filePath, currentHash))
			{
				if (logActions)
					Log.Information($"{fileName} hash matches existing file {Path.GetFileName(filePath)}. Reusing.");

				return Path.GetFullPath(filePath);
			}
		}

		string targetPath = Path.Combine(targetDir, fileName);
		bool useSuffixedName = false;
		if (File.Exists(targetPath))
		{
			try
			{
				File.Delete(targetPath);
			}
			catch
			{
				// File is likely in use, fall back to a uniquely suffixed copy
				useSuffixedName = true;
			}
		}

		if (useSuffixedName)
		{
			string uniqueSuffix = DateTime.UtcNow.Ticks.ToString("x");
			targetPath = Path.Combine(targetDir, $"{nameNoExt}.{uniqueSuffix}{ext}");
		}

		File.Copy(sourcePath, targetPath, overwrite: true);

		if (logActions)
			Log.Information($"Staged module file: {Path.GetFileName(targetPath)}");

		return Path.GetFullPath(targetPath);
	}

	public override async Task Initialize()
	{
		_ = Task.Run(ExtractStandardLibrary);
		await base.Initialize();
	}

	private static string ComputeFileHash(string filePath)
	{
		using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
		return Convert.ToHexStringLower(SHA256.HashData(fs));
	}

	private static bool FileMatchesHash(string filePath, string expectedHash)
	{
		try
		{
			return ComputeFileHash(filePath) == expectedHash;
		}
		catch
		{
			return false;
		}
	}

	private static string ToAnyFilter(params Type[] types)
	{
		var builder = new StringBuilder();
		builder.Append("Any|");

		foreach (Type type in types)
			builder.Append($"*{GetFileTypeFilter(type).Extension};");

		foreach (Type type in types)
		{
			builder.Append('|');
			builder.Append(GetFileTypeName(type));
			builder.Append('|');
			builder.Append($"*{GetFileTypeFilter(type).Extension}");
		}

		return builder.ToString();
	}

	private static string ToFilter(Type type)
	{
		var builder = new StringBuilder();
		builder.Append(GetFileTypeName(type));
		builder.Append('|');
		builder.Append($"*{GetFileTypeFilter(type).Extension}");
		return builder.ToString();
	}

	private static List<FileFilter> ToFileFilters(params Type[] types)
	{
		List<FileFilter> results = new();

		foreach (Type type in types)
			results.Add(GetFileTypeFilter(type));

		return results;
	}

	private static string GetFileTypeName(Type fileType)
	{
		if (!s_typeNameLookup.TryGetValue(fileType, out string? name))
		{
			if (Activator.CreateInstance(fileType) is not FileBase file)
				throw new Exception($"Failed to create instance of file type: {fileType}");

			name = file.TypeName;
			s_typeNameLookup.Add(fileType, name);
		}

		return name;
	}

	private static FileFilter GetFileTypeFilter(Type fileType)
	{
		if (!s_fileTypeFilterLookup.TryGetValue(fileType, out FileFilter? filter))
		{
			if (Activator.CreateInstance(fileType) is not FileBase file)
				throw new Exception($"Failed to create instance of file type: {fileType}");

			filter = file.GetFilter();
			s_fileTypeFilterLookup.Add(fileType, filter);
		}

		return filter;
	}

	private static async Task ExtractStandardLibrary()
	{
		try
		{
			// Delete the legacy library if it exists
			DirectoryInfo legacyLibDir = new(ParseToFilePath(LegacyLibDirectory));
			if (legacyLibDir.Exists)
			{
				SetAttributesNormal(legacyLibDir);
				legacyLibDir.Delete(true);
			}

			DirectoryInfo libDir = new(ParseToFilePath(StandardLibDirectory));
			string checksumFile = Path.Combine(libDir.FullName, "checksum.txt");

			// Determine whether to replace the library contents based on checksum comparison
			string currentArchiveChecksum;
			using (Stream embedded = EmbeddedFileUtility.Load("Data\\StandardLibrary.tar.gz"))
			{
				byte[] hashBytes = await SHA256.HashDataAsync(embedded);
				currentArchiveChecksum = Convert.ToHexStringLower(hashBytes);
			}

			// Check existing checksum file
			if (libDir.Exists && File.Exists(checksumFile))
			{
				try
				{
					string existingChecksum = (await File.ReadAllTextAsync(checksumFile)).Trim();

					if (string.Equals(existingChecksum, currentArchiveChecksum, StringComparison.OrdinalIgnoreCase))
					{
						Log.Debug("Standard pose library is up to date.");
						return;
					}

					Log.Information("Standard pose library checksum mismatch or archive updated. Re-extracting...");
				}
				catch (Exception ex)
				{
					Log.Warning(ex, "Failed to read standard library checksum file. Proceeding with re-extraction...");
				}

				SetAttributesNormal(libDir);
				libDir.Delete(true);
			}

			libDir.Create();
			SetAttributesNormal(libDir);

			// Load the embedded archive and extract it
			{
				using Stream embedded = EmbeddedFileUtility.Load("Data\\StandardLibrary.tar.gz");
				using var gzipStream = new GZipStream(embedded, CompressionMode.Decompress);
				using var reader = new TarReader(gzipStream);

				while (reader.GetNextEntry() is TarEntry entry)
				{
					if (entry.EntryType == TarEntryType.Directory)
						continue;

					string entryName = entry.Name;

					int slashIndex = entryName.IndexOf('/');
					if (slashIndex >= 0)
						entryName = entryName[(slashIndex + 1)..];

					if (string.IsNullOrEmpty(entryName))
						continue;

					string destPath = Path.Combine(libDir.FullName, entryName);
					string? destDir = Path.GetDirectoryName(destPath);
					if (destDir != null && !Directory.Exists(destDir))
						Directory.CreateDirectory(destDir);

					entry.ExtractToFile(destPath, overwrite: true);
				}
			}

			await File.WriteAllTextAsync(checksumFile, currentArchiveChecksum);

			Log.Information($"Extracted standard library");
		}
		catch (Exception ex)
		{
			Log.Error(ex, "Failed to extract standard library");
		}
	}

	private static Shortcut GetCachedShortcut(ref CachedShortcut? cache, string rawPath, string icon, string key)
	{
		CachedShortcut? entry = cache;
		if (entry == null || !string.Equals(entry.RawPath, rawPath, StringComparison.Ordinal))
		{
			entry = new CachedShortcut(rawPath, new Shortcut(new DirectoryInfo(ParseToFilePath(rawPath)), icon, key));
			cache = entry;
		}

		return entry.Instance;
	}

	private sealed record CachedShortcut(string RawPath, Shortcut Instance);
}

public class Shortcut
{
	public Shortcut(DirectoryInfo dir, string icon, string key)
	{
		this.Directory = dir;
		this.LabelKey = key;

		if (!string.IsNullOrEmpty(icon))
		{
			try
			{
				var newIcon = new BitmapImage(new Uri($"pack://application:,,,/Anamnesis;component/Assets/{icon}"));
				newIcon.Freeze();
				this.Icon = newIcon;
			}
			catch (Exception ex)
			{
				Log.Error(ex, $"Failed to load icon for shortcut: {icon}");
			}
		}
	}

	public DirectoryInfo Directory { get; private set; }
	public ImageSource? Icon { get; private set; }
	public string LabelKey { get; private set; }

	public string Path => FileService.ParseFromFilePath(this.Directory.FullName);
}
