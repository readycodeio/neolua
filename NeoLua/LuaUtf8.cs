// UTF-8 encoding adapted from Lua 5.4.9 (luaO_utf8esc in lobject.c).
// Copyright (C) 1994-2026 Lua.org, PUC-Rio.
//
// Permission is hereby granted, free of charge, to any person obtaining
// a copy of this software and associated documentation files (the
// "Software"), to deal in the Software without restriction, including
// without limitation the rights to use, copy, modify, merge, publish,
// distribute, sublicense, and/or sell copies of the Software, and to
// permit persons to whom the Software is furnished to do so, subject to
// the following conditions:
//
// The above copyright notice and this permission notice shall be
// included in all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
// EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
// MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.
// IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY
// CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,
// TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE
// SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

using System;

namespace Neo.IronLua
{
	internal static class LuaUtf8
	{
		// Lua accepts all 31-bit values, including surrogates and 5- or 6-byte sequences.
		// Both the lexer and utf8.char validate the range before calling this method.
		internal static int Encode(int codepoint, Span<byte> destination)
		{
			if (codepoint < 0x80)
			{
				destination[0] = (byte)codepoint;
				return 1;
			}

			Span<byte> buffer = stackalloc byte[6];
			int start = buffer.Length;
			int firstByteMask = 0x3f;
			do
			{
				buffer[--start] = (byte)(0x80 | (codepoint & 0x3f));
				codepoint >>= 6;
				firstByteMask >>= 1;
			} while (codepoint > firstByteMask);
			buffer[--start] = unchecked((byte)((~firstByteMask << 1) | codepoint));
			buffer[start..].CopyTo(destination);
			return buffer.Length - start;
		}
	}
}
