using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Neo.IronLua
{
	public partial class Lua
	{
		// Maximum wire size including ESC and the Base64 expansion, shared with reader and file loads.
		internal const int MaxDumpLength = 16 * 1024 * 1024;
		private const int DumpHeaderLength = 16;
		private const int DumpTagLength = HMACSHA256.HashSizeInBytes;
		private const int MaxDumpPayload = (MaxDumpLength - 1) / 4 * 3 - DumpHeaderLength - DumpTagLength;

		private readonly byte[] dumpKey;
		private volatile bool dumpKeyDisposed;

		internal bool DumpEnabled => dumpKey != null && !dumpKeyDisposed;

		private void DisposeDumpKey()
		{
			if (dumpKey == null)
				return;
			lock (dumpKey)
			{
				dumpKeyDisposed = true;
				CryptographicOperations.ZeroMemory(dumpKey);
			}
		}

		private void ComputeDumpTag(ReadOnlySpan<byte> data, Span<byte> tag)
		{
			// Never sign or verify with a partially or fully erased key.
			lock (dumpKey)
			{
				if (!DumpEnabled)
					throw new InvalidDataException();
				HMACSHA256.HashData(dumpKey, data, tag);
			}
		}

		private void WriteDumpHeader(Span<byte> header, int payloadLength)
		{
			Encoding.ASCII.GetBytes("NeoLua", header);
			header[6] = 1; // Wire format version.
			header[7] = 1; // Increment for incompatible code generation changes.
			header[8] = 10; // .NET runtime major version.
			header[9] = (byte)NumberType;
			header[10] = header[11] = 0; // Reserved flags.
			BinaryPrimitives.WriteInt32LittleEndian(header[12..], payloadLength);
		}

		private string SealDump(byte[] payload)
		{
			if (!DumpEnabled || Environment.Version.Major != 10 || payload == null || payload.Length > MaxDumpPayload)
				throw new InvalidDataException();

			var bytes = new byte[DumpHeaderLength + payload.Length + DumpTagLength];
			WriteDumpHeader(bytes, payload.Length);
			payload.CopyTo(bytes, DumpHeaderLength);
			ComputeDumpTag(bytes.AsSpan(0, bytes.Length - DumpTagLength), bytes.AsSpan(bytes.Length - DumpTagLength));
			return string.Create(1 + (bytes.Length + 2) / 3 * 4, bytes, static (frame, data) =>
			{
				frame[0] = '\u001b';
				if (!Convert.TryToBase64Chars(data, frame[1..], out _))
					throw new InvalidDataException();
			});
		}

		private byte[] OpenDump(string frame)
		{
			if (!DumpEnabled || Environment.Version.Major != 10 || string.IsNullOrEmpty(frame)
				|| frame.Length > MaxDumpLength || frame[0] != '\u001b')
				throw new InvalidDataException();

			var encoded = frame.AsSpan(1);
			if (encoded.Length % 4 != 0 || encoded.Length / 4 * 3 < DumpHeaderLength + DumpTagLength)
				throw new InvalidDataException();

			var bytes = new byte[encoded.Length / 4 * 3];
			// Convert skips whitespace. Any skipped quartet would leave at least three bytes unused.
			if (!Convert.TryFromBase64Chars(encoded, bytes, out var length)
				|| length < DumpHeaderLength + DumpTagLength || length < bytes.Length - 2)
				throw new InvalidDataException();

			// Only the last quartet can be padded. Re-encode it to reject nonzero padding bits.
			var decoded = bytes.AsSpan(0, length);
			Span<char> tail = stackalloc char[4];
			if (!Convert.TryToBase64Chars(decoded[(bytes.Length - 3)..], tail, out _)
				|| !tail.SequenceEqual(encoded[^4..]))
				throw new InvalidDataException();

			var data = decoded[..^DumpTagLength];
			Span<byte> header = stackalloc byte[DumpHeaderLength];
			WriteDumpHeader(header, data.Length - DumpHeaderLength);
			if (!data[..DumpHeaderLength].SequenceEqual(header))
				throw new InvalidDataException();

			Span<byte> tag = stackalloc byte[DumpTagLength];
			ComputeDumpTag(data, tag);
			if (!CryptographicOperations.FixedTimeEquals(tag, decoded[^DumpTagLength..]))
				throw new InvalidDataException();
			return data[DumpHeaderLength..].ToArray();
		}
	}
}
