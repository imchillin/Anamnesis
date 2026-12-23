// © Anamnesis.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Serialization.Json;
using System.Xml;

namespace PoseFileCOMHandler
{
	[ComVisible(true)]
	[ClassInterface(ClassInterfaceType.None)]
	[Guid("3908774C-CD56-4E9B-9CE2-871A978652A6")]
	public sealed class JsonBase64ThumbHandler : IInitializeWithStream, IThumbnailProvider
	{
		private const int HRESULT_OK = 0;
		private const int HRESULT_FAIL = unchecked((int)0x80004005);
		private const int HRESULT_INVALID_ARG = unchecked((int)0x80070057);

		private IStream? sourceStream;

		int IInitializeWithStream.Initialize(IStream pstream, uint grfMode)
		{
			if (pstream == null)
				return HRESULT_INVALID_ARG;

			this.ReleaseSourceStream();
			this.sourceStream = pstream;
			return HRESULT_OK;
		}

		int IThumbnailProvider.GetThumbnail(uint cx, out IntPtr phbmp, out WTS_ALPHATYPE pdwAlpha)
		{
			phbmp = IntPtr.Zero;
			pdwAlpha = WTS_ALPHATYPE.WTSAT_UNKNOWN;

			if (cx == 0 || this.sourceStream == null)
				return HRESULT_FAIL;

			try
			{
				using Bitmap? thumbnail = this.GetThumbnailImage(cx);
				if (thumbnail == null)
					return HRESULT_FAIL;

				phbmp = thumbnail.GetHbitmap();
				pdwAlpha = WTS_ALPHATYPE.WTSAT_ARGB;
				return HRESULT_OK;
			}
			catch (Exception ex)
			{
				Debug.WriteLine($"COM: Failed to generate thumbnail: {ex}");
				return HRESULT_FAIL;
			}
			finally
			{
				this.ReleaseSourceStream();
			}
		}

		private void ReleaseSourceStream()
		{
			if (this.sourceStream == null)
				return;

			if (Marshal.IsComObject(this.sourceStream))
				Marshal.ReleaseComObject(this.sourceStream);

			this.sourceStream = null;
		}

		/// <summary>
		/// Explorer asks for a square thumbnail of up to `width` pixels.
		/// </summary>
		/// <param name="width">Max width and height of the thumbnail in pixels.</param>
		/// <returns>A Bitmap at or below that size (never upscaled), or null.</returns>
		private Bitmap? GetThumbnailImage(uint width)
		{
			Debug.WriteLine("COM: Entered GetThumbnailImage");
			if (this.sourceStream == null)
				return null;

			string? base64 = null;

			using (ComReadStream stream = new(this.sourceStream))
			{
				stream.Position = 0;

				using XmlDictionaryReader jsonReader = JsonReaderWriterFactory.CreateJsonReader(stream, XmlDictionaryReaderQuotas.Max);
				while (jsonReader.Read())
				{
					if (jsonReader.NodeType == XmlNodeType.Element &&
						jsonReader.Depth == 1 &&
						jsonReader.Name == "Base64Image")
					{
						if (jsonReader.GetAttribute("type") == "string")
							base64 = jsonReader.ReadElementContentAsString();

						break;
					}
				}
			}

			if (string.IsNullOrEmpty(base64))
			{
				Debug.WriteLine("COM: Base64Image is null or empty");
				return null;
			}

			int comma = base64!.IndexOf(',');
			if (comma >= 0)
				base64 = base64.Substring(comma + 1);

			byte[] bytes = Convert.FromBase64String(base64);

			using MemoryStream ms = new(bytes);
			using Image img = Image.FromStream(ms);

			if (img.Width <= 0 || img.Height <= 0)
				return null;

			double scale = Math.Min(1.0, (double)width / Math.Max(img.Width, img.Height));
			int thumbW = Math.Max(1, (int)(img.Width * scale));
			int thumbH = Math.Max(1, (int)(img.Height * scale));

			return new Bitmap(img, thumbW, thumbH);
		}
	}
}
