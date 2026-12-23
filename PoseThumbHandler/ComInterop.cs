// © Anamnesis.
// Licensed under the MIT license.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace PoseFileCOMHandler
{
	internal enum WTS_ALPHATYPE : uint
	{
		WTSAT_UNKNOWN = 0x0,
		WTSAT_RGB = 0x1,
		WTSAT_ARGB = 0x2,
	}

	[ComImport]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	[Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f")]
	internal interface IInitializeWithStream
	{
		[PreserveSig]
		int Initialize(IStream pstream, uint grfMode);
	}

	[ComImport]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	[Guid("e357fccd-a995-4576-b01f-234630154e96")]
	internal interface IThumbnailProvider
	{
		[PreserveSig]
		int GetThumbnail(uint cx, out IntPtr phbmp, out WTS_ALPHATYPE pdwAlpha);
	}

	/// <summary>
	/// A read-only <see cref="Stream"/> adapter over a COM <see cref="IStream"/>.
	/// </summary>
	/// <remarks>
	/// Based on SharpShell's <c>ComStream</c> implementation:
	/// <see href="https://github.com/dwmkerr/sharpshell/blob/main/SharpShell/SharpShell/Helpers/ComStream.cs"/>.
	/// </remarks>
	internal sealed class ComReadStream(IStream comStream) : Stream
	{
		private const int STATFLAG_NONAME = 1;

		public override bool CanRead => true;
		public override bool CanSeek => true;
		public override bool CanWrite => false;

		public override long Length
		{
			get
			{
				comStream.Stat(out System.Runtime.InteropServices.ComTypes.STATSTG stat, STATFLAG_NONAME);
				return stat.cbSize;
			}
		}

		public override long Position
		{
			get => this.Seek(0, SeekOrigin.Current);
			set => this.Seek(value, SeekOrigin.Begin);
		}

		public override int Read(byte[] buffer, int offset, int count)
		{
			if (buffer == null)
				throw new ArgumentNullException(nameof(buffer));

			if (offset < 0 || count < 0 || offset + count > buffer.Length)
				throw new ArgumentOutOfRangeException(nameof(count));

			if (count == 0)
				return 0;

			IntPtr pcbRead = Marshal.AllocCoTaskMem(sizeof(int));
			try
			{
				if (offset == 0)
				{
					comStream.Read(buffer, count, pcbRead);
					return Marshal.ReadInt32(pcbRead);
				}

				byte[] temp = new byte[count];
				comStream.Read(temp, count, pcbRead);
				int bytesRead = Marshal.ReadInt32(pcbRead);
				if (bytesRead > 0)
					Buffer.BlockCopy(temp, 0, buffer, offset, bytesRead);

				return bytesRead;
			}
			finally
			{
				Marshal.FreeCoTaskMem(pcbRead);
			}
		}

		public override long Seek(long offset, SeekOrigin origin)
		{
			IntPtr newPosPtr = Marshal.AllocCoTaskMem(sizeof(long));
			try
			{
				comStream.Seek(offset, (int)origin, newPosPtr);
				return Marshal.ReadInt64(newPosPtr);
			}
			finally
			{
				Marshal.FreeCoTaskMem(newPosPtr);
			}
		}

		public override void Flush()
		{
		}

		public override void SetLength(long value)
		{
			throw new NotSupportedException();
		}

		public override void Write(byte[] buffer, int offset, int count)
		{
			throw new NotSupportedException();
		}
	}
}
