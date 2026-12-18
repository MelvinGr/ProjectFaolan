using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Faolan.Play
{
	/// <summary>
	///     The NTFS links the shadow install is made of: hard links for files and junctions for directories. Neither
	///     needs administrator rights or Windows developer mode, which a symbolic link would.
	/// </summary>
	[SupportedOSPlatform("windows")]
	internal static partial class NativeLinks
	{
		private const uint FileFlagBackupSemantics = 0x02000000;
		private const uint FileFlagOpenReparsePoint = 0x00200000;
		private const uint FileShareAll = 0x7;
		private const uint FsctlSetReparsePoint = 0x000900A4;
		private const uint GenericWrite = 0x40000000;
		private const uint IoReparseTagMountPoint = 0xA0000003;
		private const uint OpenExisting = 3;

		/// <summary>Creates <paramref name="link" /> as a hard link to the existing file <paramref name="target" />.</summary>
		public static void CreateHardLink(string link, string target)
		{
			if (!CreateHardLinkW(link, target, IntPtr.Zero))
				throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not link {link} to {target}");
		}

		/// <summary>
		///     Creates <paramref name="link" /> as a junction (a mount-point reparse point) to the directory
		///     <paramref name="target" />.
		/// </summary>
		/// <remarks>
		///     The reparse buffer holds two names: the substitute name the filesystem follows, an NT path
		///     (<c>\??\D:\dir</c>), and the print name tools display. Each is stored with a terminating NUL that its length
		///     does not count.
		/// </remarks>
		public static void CreateJunction(string link, string target)
		{
			var substitute = Encoding.Unicode.GetBytes(@"\??\" + Path.GetFullPath(target));
			var print = Encoding.Unicode.GetBytes(Path.GetFullPath(target));

			var pathBufferLength = substitute.Length + 2 + print.Length + 2;
			var buffer = new byte[16 + pathBufferLength];
			var span = buffer.AsSpan();
			BitConverter.TryWriteBytes(span[0..], IoReparseTagMountPoint);
			BitConverter.TryWriteBytes(span[4..], (ushort)(8 + pathBufferLength)); // ReparseDataLength
			BitConverter.TryWriteBytes(span[8..], (ushort)0); // SubstituteNameOffset
			BitConverter.TryWriteBytes(span[10..], (ushort)substitute.Length);
			BitConverter.TryWriteBytes(span[12..], (ushort)(substitute.Length + 2)); // PrintNameOffset
			BitConverter.TryWriteBytes(span[14..], (ushort)print.Length);
			substitute.CopyTo(span[16..]);
			print.CopyTo(span[(16 + substitute.Length + 2)..]);

			Directory.CreateDirectory(link);
			try
			{
				using var handle = CreateFileW(link, GenericWrite, FileShareAll, IntPtr.Zero, OpenExisting,
					FileFlagBackupSemantics | FileFlagOpenReparsePoint, IntPtr.Zero);
				if (handle.IsInvalid)
					throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not open {link}");

				if (!DeviceIoControl(handle, FsctlSetReparsePoint, buffer, (uint)buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
					throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not point {link} at {target}");
			}
			catch
			{
				Directory.Delete(link);
				throw;
			}
		}

		/// <summary>
		///     Whether two paths name the same file on disk: the same volume and file index, which is what a hard link
		///     shares with its target. False when either cannot be opened.
		/// </summary>
		/// <remarks>
		///     The files are opened with no access rights, which succeeds even while the client holds one open
		///     exclusively.
		/// </remarks>
		public static bool IsSameFile(string a, string b)
		{
			return FileId(a) is { } idA && FileId(b) is { } idB && idA == idB;
		}

		private static (uint Volume, uint High, uint Low)? FileId(string path)
		{
			using var handle = CreateFileW(path, 0, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
			if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info))
				return null;

			return (info.VolumeSerialNumber, info.FileIndexHigh, info.FileIndexLow);
		}

		[LibraryImport("kernel32.dll", EntryPoint = "CreateHardLinkW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
		[return: MarshalAs(UnmanagedType.Bool)]
		private static partial bool CreateHardLinkW(string newFileName, string existingFileName, IntPtr securityAttributes);

		[LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
		private static partial SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
			uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

		[LibraryImport("kernel32.dll", SetLastError = true)]
		[return: MarshalAs(UnmanagedType.Bool)]
		private static partial bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, byte[] inBuffer, uint inBufferSize,
			IntPtr outBuffer, uint outBufferSize, out uint bytesReturned, IntPtr overlapped);

		[LibraryImport("kernel32.dll", SetLastError = true)]
		[return: MarshalAs(UnmanagedType.Bool)]
		private static partial bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation info);

		// Pack = 4: the native FILETIME members are two DWORDs, 4-byte aligned, which a long would misalign.
		[StructLayout(LayoutKind.Sequential, Pack = 4)]
		private struct ByHandleFileInformation
		{
			public uint FileAttributes;
			public long CreationTime;
			public long LastAccessTime;
			public long LastWriteTime;
			public uint VolumeSerialNumber;
			public uint FileSizeHigh;
			public uint FileSizeLow;
			public uint NumberOfLinks;
			public uint FileIndexHigh;
			public uint FileIndexLow;
		}
	}
}
