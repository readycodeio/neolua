using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class Bit32Tests : TestHelper
	{
		[TestMethod]
		public void VariadicFunctionsUseLowBitsOfExactLuaIntegers()
			=> TestCode("""
				local band = require('bit32').band
				local function operands() return 2^33 + 1, '0x100000002', '4.0' end
				local all = band(-2^33 - 1)
				return type(all), math.type(all), all + 1, band(0x20000000000001),
				       bit32.bor(operands()), bit32.bxor(3, operands()),
				       bit32.btest(2^32, -1), bit32.bnot(' -0x1 '), bit32.bor('0x1.2p3')
				""", "number", "integer", 4294967296L, 1, 7, 4, false, 0, 9);

		[TestMethod]
		public void EmptyArgumentsDifferFromASingleNil()
			=> TestCode("""
				local function none() end
				local function pass(f, ...) return f(...) end
				return bit32.band(none()), bit32.bor(), bit32.bxor(), bit32.btest(),
				       (pcall(bit32.band, nil)), (pcall(pass, bit32.bor, nil)),
				       (pcall(bit32.bxor, nil)), (pcall(bit32.btest, nil))
				""", 4294967295L, 0, 0, true, false, false, false, false);

		[TestMethod]
		public void DisplacementsKeepTheirSignAndRange()
			=> TestCode("""
				local large = 2^32 + 1
				return bit32.lshift(1, large), bit32.rshift(1, -large),
				       bit32.arshift(0x180000000, 32), bit32.arshift(0x100000001, large),
				       bit32.arshift(-1, -32), bit32.lrotate(1, large),
				       bit32.rrotate(1, -large), bit32.rshift(2^32 + 4, '1')
				""", 0, 0, 4294967295L, 0, 0, 2, 2, 2);

		[TestMethod]
		public void FieldsDefaultToOneBitEvenWithExplicitNil()
			=> TestCode("""
				return bit32.extract('0x100000008', '3', nil),
				       bit32.replace(2^32, -1, 31, nil),
				       bit32.replace(-1, 2^32 + 5, 0, 32, 'ignored')
				""", 1, 2147483648L, 5);

		[TestMethod]
		[DataRow("band, 0, 1.5", "bad argument #2 to 'bit32.band' (number has no integer representation)")]
		[DataRow("bor, '1.5'", "bad argument #1 to 'bit32.bor' (number has no integer representation)")]
		[DataRow("bxor, 2^63", "bad argument #1 to 'bit32.bxor' (number has no integer representation)")]
		[DataRow("btest, false", "bad argument #1 to 'bit32.btest' (number expected, got boolean)")]
		[DataRow("bnot", "bad argument #1 to 'bit32.bnot' (number expected, got no value)")]
		[DataRow("arshift, nil, false", "bad argument #1 to 'bit32.arshift' (number expected, got nil)")]
		[DataRow("rshift, nil, false", "bad argument #2 to 'bit32.rshift' (number expected, got boolean)")]
		[DataRow("lrotate", "bad argument #2 to 'bit32.lrotate' (number expected, got no value)")]
		[DataRow("lshift, 1, nil", "bad argument #2 to 'bit32.lshift' (number expected, got nil)")]
		[DataRow("rrotate, 1, 'bad'", "bad argument #2 to 'bit32.rrotate' (number expected, got string)")]
		[DataRow("extract, 0, -1", "bad argument #2 to 'bit32.extract' (field cannot be negative)")]
		[DataRow("replace, 0, 0, 0, 0", "bad argument #4 to 'bit32.replace' (width must be positive)")]
		[DataRow("extract, 0, 2^32", "trying to access non-existent bits")]
		[DataRow("replace, 0, 0, 31, 2", "trying to access non-existent bits")]
		public void RejectsInvalidArguments(string call, string message)
			=> TestCode($"return pcall(bit32.{call})", false, message);

		[TestMethod]
		public void ModuleSupportsTableLookupAndFunctionAliases()
			=> TestCode("""
				local module = require('bit32')
				local key, count = 'bnot', 0
				for _, f in pairs(module) do
					assert(type(f) == 'function')
					count = count + 1
				end
				return type(module), module == bit32, package.loaded.bit32 == module,
				       count, pcall(module[key], 0)
				""", "table", true, true, 12, true, 4294967295L);

		[TestMethod]
		public void ExtremeCountsAndFieldBoundsCannotOverflow()
			=> TestCode("""
				local min, max = math.mininteger, math.maxinteger
				return bit32.lshift(1, min), bit32.rshift(1, min), bit32.arshift(-1, min),
				       bit32.lrotate(1, min), bit32.rrotate(1, min),
				       (pcall(bit32.extract, 1, max)), (pcall(bit32.replace, 0, 1, 1, max))
				""", 0, 0, 0, 1, 1, false, false);

		[TestMethod]
		public void ExplicitClrMethodKeepsItsTextIdentityAcrossLookups()
			=> TestCode("""
				local t = clr.Neo.IronLua.LuaLibraryBit32
				return tostring(t.bor) == tostring(t.bor)
				""", true);

		[TestMethod]
		public void ClrMethodsHandleExtremeDisplacementsAndFields()
		{
			Assert.AreEqual(0U, LuaLibraryBit32.arshift(-1, int.MinValue));
			Assert.AreEqual(uint.MaxValue, LuaLibraryBit32.arshift(int.MinValue, 32));
			Assert.AreEqual(0U, LuaLibraryBit32.lshift(1, int.MinValue));
			Assert.AreEqual(0U, LuaLibraryBit32.rshift(1, int.MinValue));
			Assert.ThrowsExactly<ArgumentException>(() => LuaLibraryBit32.extract(0, int.MaxValue, 1));
		}
	}
}
