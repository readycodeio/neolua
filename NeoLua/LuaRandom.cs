// Random number generation adapted from Lua 5.4.9 (lmathlib.c).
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
using System.Numerics;

namespace Neo.IronLua
{
	public partial class Lua
	{
		private LuaRandom randomState;
		internal LuaRandom RandomState => randomState ??= new LuaRandom();
	}

	// Each Lua engine binds its own pair of functions to one xoshiro256** state.
	internal sealed class LuaRandom
	{
		private ulong s0, s1, s2, s3;

		internal Func<object[], object> Draw { get; }
		internal Func<object[], LuaResult> Reseed { get; }

		internal LuaRandom()
		{
			var (x, y) = AutomaticSeeds();
			Seed(x, y);
			Draw = random;
			Reseed = randomseed;
		}

		private ulong Next()
		{
			var result = unchecked(BitOperations.RotateLeft(s1 * 5, 7) * 9);
			var shift = s1 << 17;
			s2 ^= s0;
			s3 ^= s1;
			s1 ^= s2;
			s0 ^= s3;
			s2 ^= shift;
			s3 = BitOperations.RotateLeft(s3, 45);
			return result;
		}

		private void Seed(long x, long y)
		{
			s0 = unchecked((ulong)x);
			s1 = 0xff;
			s2 = unchecked((ulong)y);
			s3 = 0;
			for (var i = 0; i < 16; i++)
				Next();
		}

		// Use a fresh second seed in place of Lua's state address.
		private static (long, long) AutomaticSeeds()
			=> (DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Random.Shared.NextInt64());

		private LuaResult randomseed([LuaArgumentList] params object[] args)
		{
			var (x, y) = args.Length == 0 ? AutomaticSeeds() :
				(LuaLibraryArguments.Integer("math", nameof(randomseed), args, 1),
				 LuaLibraryArguments.Integer("math", nameof(randomseed), args, 2, 0));
			Seed(x, y);
			return new LuaResult(Lua.BoxInteger(x), Lua.BoxInteger(y));
		}

		private ulong DrawBits(int argumentCount)
		{
			// Lua consumes a draw even if the argument checks fail.
			var bits = Next();
			if (argumentCount > 2)
				throw new LuaRuntimeException("wrong number of arguments", 1, true);
			return bits;
		}

		// In a colon call the math library itself occupies the first argument.
		// random consumes a draw and checks arity before validating that argument.
		internal object RejectMethodCall(string name, [LuaArgumentList] params object[] args)
		{
			if (name == nameof(random))
				DrawBits(args.Length + 1);
			throw new LuaRuntimeException($"calling '{name}' on bad self (number expected, got table)", 1, true);
		}

		private object random([LuaArgumentList] params object[] args)
		{
			var bits = DrawBits(args.Length);
			if (args.Length == 0)
				return (bits >> 11) * (1.0 / (1UL << 53));

			var first = LuaLibraryArguments.Integer("math", nameof(random), args, 1);
			if (args.Length == 1 && first == 0)
				return Lua.BoxInteger(unchecked((long)bits));

			var low = args.Length == 1 ? 1 : first;
			var high = args.Length == 1 ? first : LuaLibraryArguments.Integer("math", nameof(random), args, 2);
			if (low > high)
				throw LuaLibraryArguments.Error("math", nameof(random), 1, "interval is empty");

			// The inclusive range may span all 64 bits. Mask to the smallest
			// covering power of two and reject excess values to avoid bias.
			var width = unchecked((ulong)high - (ulong)low);
			var mask = width == 0 ? 0 : ulong.MaxValue >> BitOperations.LeadingZeroCount(width);
			while ((bits & mask) > width)
				bits = Next();
			return Lua.BoxInteger(unchecked(low + (long)(bits & mask)));
		}
	}
}
