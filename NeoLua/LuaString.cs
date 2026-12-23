using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;
using System.Threading;

namespace Neo.IronLua
{
	// A string is ordinary UTF-16 except that isolated DC80..DCFF stand for
	// bytes rejected by strict UTF-8 decoding (Python's surrogateescape).
	internal static class LuaString
	{
		internal static char EscapeByte(byte value)
			=> value < 128 ? (char)value : (char)(0xdc00 + value);

		// Invalid format options are reported as a single byte. Taking a
		// UTF-16 code unit could leave a lone high surrogate in the message.
		internal static char OptionByte(string format, int index)
			=> char.IsAscii(format[index]) ? format[index] : EscapeByte(Bytes(format[index..])[0]);

		internal static string Decode(ReadOnlySpan<byte> bytes)
		{
			if (bytes.IsEmpty)
				return string.Empty;

			char[] rented = null;
			Span<char> buffer = bytes.Length <= 256 ? stackalloc char[bytes.Length]
				: (rented = ArrayPool<char>.Shared.Rent(bytes.Length));
			try
			{
				int length = 0;
				while (!bytes.IsEmpty)
				{
					// Even when every byte is escaped, the buffer has enough room.
					var status = Utf8.ToUtf16(bytes, buffer[length..], out int read, out int written, replaceInvalidSequences: false);
					length += written;
					bytes = bytes[read..];
					if (status == OperationStatus.InvalidData)
					{
						buffer[length++] = EscapeByte(bytes[0]);
						bytes = bytes[1..];
					}
				}
				return new string(buffer[..length]);
			}
			finally
			{
				if (rented != null)
					ArrayPool<char>.Shared.Return(rented);
			}
		}

		// Count into a reusable scratch span on a length-only request. The
		// transcoder consumes valid pairs before reporting an isolated low surrogate.
		private static int Encode(ReadOnlySpan<char> text, Span<byte> destination, bool countOnly)
		{
			int length = 0;
			while (!text.IsEmpty)
			{
				var output = countOnly ? destination : destination[length..];
				var status = Utf8.FromUtf16(text, output, out int read, out int written, replaceInvalidSequences: false);
				length = checked(length + written);
				text = text[read..];
				if (status == OperationStatus.InvalidData)
				{
					if (text[0] is < '\udc80' or > '\udcff')
						throw new EncoderFallbackException("Lua string contains an unpaired UTF-16 surrogate.");
					if (!countOnly)
						destination[length] = (byte)text[0];
					length = checked(length + 1);
					text = text[1..];
				}
			}
			return length;
		}

		// Rotate two weak identity tables. Reserve space for a view on admission,
		// but allocate it only on first byte access. Dead keys and their views
		// can be collected immediately, even before the next rotation.
		private const int MaxEntries = 8192;
		private const int MaxBytes = 16 * 1024 * 1024;
		private static readonly object cacheLock = new object();
		private static volatile ConditionalWeakTable<string, Entry> current = new ConditionalWeakTable<string, Entry>();
		private static volatile ConditionalWeakTable<string, Entry> previous = new ConditionalWeakTable<string, Entry>();
		private static int entries, reservedBytes;

		private sealed class Entry
		{
			internal readonly int Length;
			private byte[] data;
			private WeakReference<byte[]> oversized;

			internal Entry(string text)
			{
				Length = Ascii.IsValid(text) ? text.Length : Encode(text, stackalloc byte[512], true);
			}

			internal byte[] GetBytes(string text)
			{
				var bytes = Volatile.Read(ref data);
				if (bytes != null)
					return bytes;
				lock (this)
				{
					if (data != null)
						return data;
					if (oversized != null && oversized.TryGetTarget(out bytes))
						return bytes;

					bytes = new byte[Length];
					Encode(text, bytes, false);
					if (Length <= MaxBytes)
						Volatile.Write(ref data, bytes);
					else
						oversized = new WeakReference<byte[]>(bytes);
					return bytes;
				}
			}
		}

		private static bool TryLookup(string text, out Entry entry)
			=> current.TryGetValue(text, out entry) || previous.TryGetValue(text, out entry);

		private static Entry Lookup(string text)
		{
			if (TryLookup(text, out var entry))
				return entry;

			// A cold conversion can be expensive. Keep it outside the cache lock.
			var candidate = new Entry(text);
			lock (cacheLock)
			{
				if (TryLookup(text, out entry))
					return entry;
				int size = candidate.Length <= MaxBytes ? candidate.Length : 0;
				if (entries >= MaxEntries || size > MaxBytes - reservedBytes)
				{
					previous = current;
					current = new ConditionalWeakTable<string, Entry>();
					entries = reservedBytes = 0;
				}
				current.Add(text, candidate);
				entries++;
				reservedBytes += size;
				return candidate;
			}
		}

		internal static int Length(string text) => Lookup(text).Length;

		internal static ReadOnlyMemory<byte> Memory(string text) => Lookup(text).GetBytes(text);

		internal static ReadOnlySpan<byte> Bytes(string text) => Memory(text).Span;

		internal static int Compare(string left, string right)
			=> Bytes(left).SequenceCompareTo(Bytes(right));

		private static bool MayJoin(string left, string right)
			=> !string.IsNullOrEmpty(left) && !string.IsNullOrEmpty(right)
				&& left[^1] is >= '\udc80' and <= '\udcf4' && right[0] is >= '\udc80' and <= '\udcbf'
				&& (left.Length == 1 || !char.IsHighSurrogate(left[^2]));

		internal static string Concat(string left, string right)
		{
			var result = string.Concat(left, right);
			return MayJoin(left, right) ? Canonicalize(result) : result;
		}

		internal static string Concat(string[] parts)
		{
			var result = string.Concat(parts);
			string previous = null;
			foreach (var part in parts)
			{
				if (string.IsNullOrEmpty(part))
					continue;
				if (MayJoin(previous, part))
					return Canonicalize(result);
				previous = part;
			}
			return result;
		}

		// A scalar may cross up to three joins. Leave all unrelated text intact,
		// including malformed CLR input until an operation requests its bytes.
		internal static string Canonicalize(string text)
		{
			StringBuilder result = null;
			Span<byte> bytes = stackalloc byte[4];
			Span<char> chars = stackalloc char[2];
			int start = 0;
			for (int i = 0; i < text.Length - 1; i++)
			{
				if (text[i] is < '\udcc2' or > '\udcf4' || (i > 0 && char.IsHighSurrogate(text[i - 1])))
					continue;
				bytes[0] = (byte)text[i];
				int n = 1;
				while (n < 4 && i + n < text.Length && text[i + n] is >= '\udc80' and <= '\udcbf')
				{
					bytes[n] = (byte)text[i + n];
					n++;
				}
				if (Rune.DecodeFromUtf8(bytes[..n], out var scalar, out int used) != OperationStatus.Done)
					continue;

				result ??= new StringBuilder(text.Length);
				result.Append(text, start, i - start);
				result.Append(chars[..scalar.EncodeToUtf16(chars)]);
				start = i + used;
				i = start - 1;
			}
			return result == null ? text : result.Append(text, start, text.Length - start).ToString();
		}
	}
}
