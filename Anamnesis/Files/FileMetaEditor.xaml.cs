// © Anamnesis.
// Licensed under the MIT license.

namespace Anamnesis.Files;

using Anamnesis.GUI.Windows;
using Anamnesis.Services;
using Microsoft.Win32;
using PropertyChanged;
using Serilog;
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

/// <summary>
/// Interaction logic for FileMetaEditor.xaml.
/// </summary>
[AddINotifyPropertyChangedInterface]
public partial class FileMetaEditor : UserControl
{
	private readonly Dialog dlg;

	public FileMetaEditor(Dialog dlg, FileSystemInfo info, FileBase file)
	{
		this.InitializeComponent();
		this.ContentArea.DataContext = this;
		this.Info = info;
		this.File = file;
		this.dlg = dlg;

		file.Author ??= SettingsService.Current.DefaultAuthor;
	}

	public FileSystemInfo Info { get; private set; }
	public FileBase File { get; private set; }

	public string? Tags
	{
		get => this.File.Tags != null ? string.Join(", ", this.File.Tags) : null;
		set => this.File.Tags = string.IsNullOrWhiteSpace(value)
			? null
			: value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
	}

	public BitmapImage? ImageSource
	{
		get => this.File.ImageSource;
		set { }
	}

	public static void Show(FileSystemInfo info, FileBase file)
	{
		var dlg = new Dialog();
		dlg.TitleText.Text = info.Name;
		var content = new FileMetaEditor(dlg, info, file);
		dlg.ContentArea.Content = content;
		dlg.ShowDialog();
	}

	public static byte[] CompressImageToJpeg(BitmapSource source, int maxSize = 512, int jpegQuality = 80)
	{
		// Scale down if needed (keeping aspect ratio)
		BitmapSource output = source;
		if (source.PixelWidth > maxSize || source.PixelHeight > maxSize)
		{
			double scale = Math.Min((double)maxSize / source.PixelWidth, (double)maxSize / source.PixelHeight);
			double scaleX = Math.Max(1.0 / source.PixelWidth, scale);
			double scaleY = Math.Max(1.0 / source.PixelHeight, scale);
			output = new TransformedBitmap(source, new ScaleTransform(scaleX, scaleY));
		}

		// Set JPEG encoder and compression quality
		var encoder = new JpegBitmapEncoder
		{
			QualityLevel = jpegQuality,
		};

		encoder.Frames.Add(BitmapFrame.Create(output));

		using var outputStream = new MemoryStream();
		encoder.Save(outputStream);
		return outputStream.ToArray();
	}

	private void OnImageBrowseClicked(object sender, RoutedEventArgs e)
	{
		string? fileDir = Path.GetDirectoryName(this.Info.FullName)
			?? throw new Exception($"Failed to get file directory: {this.Info.FullName}");

		var dlg = new OpenFileDialog
		{
			Filter = "Images|*.jpg;*.jpeg;*.png;",
			InitialDirectory = fileDir,
			Title = "Image",
		};

		bool? result = dlg.ShowDialog();

		if (result != true)
			return;

		try
		{
			using FileStream stream = System.IO.File.OpenRead(dlg.FileName);
			BitmapFrame frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
			byte[] compressed = CompressImageToJpeg(frame);

			this.File.SetImage(compressed);
			this.ImageSource = null;
		}
		catch (Exception ex)
		{
			Log.Error(ex, $"Failed to load or compress image: {dlg.FileName}");
		}
	}

	private void OnImageClipboardClicked(object sender, RoutedEventArgs e)
	{
		BitmapSource? src = Clipboard.GetImage();
		if (src == null)
			return;

		try
		{
			byte[] compressed = CompressImageToJpeg(src);

			this.File.SetImage(compressed);
			this.ImageSource = null;
		}
		catch (Exception ex)
		{
			Log.Error(ex, "Failed to compress clipboard image.");
		}
	}

	private void OnSaveClicked(object sender, RoutedEventArgs e)
	{
		using var stream = new FileStream(this.Info.FullName, FileMode.Create);
		this.File.Serialize(stream);
		this.dlg.Close();
	}
}
