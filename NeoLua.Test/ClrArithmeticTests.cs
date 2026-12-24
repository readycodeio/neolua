using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ClrArithmeticTests : TestHelper
	{
		public readonly struct Number<T>(T value)
		{
			private readonly T value = value;
			public static implicit operator T(Number<T> x) => x.value;
		}

		public sealed class ExplicitOnly
		{
			public static explicit operator int(ExplicitOnly x) => 7;
		}

		public sealed class Right
		{
			public static implicit operator int(Right x) => 1;
			public static int operator +(long left, Right right) => 42;
		}

		private static LuaResult Evaluate(bool typed, string script, object a, object b)
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk("return " + script, "arithmetic.lua", null,
				new("a", typed ? a.GetType() : typeof(object)),
				new("b", typed ? b.GetType() : typeof(object)));
			return lua.CreateEnvironment().DoChunk(chunk, a, b);
		}

		public sealed class Width
		{
			public static string operator -(Width value, object n) => n.GetType().Name;
			public static string operator +(int n, Width value) => "int";
			public static string operator +(long n, Width value) => "long";
			public static string operator +(Width value, int n) => "int";
			public static string operator +(Width value, long n) => "long";
		}

		public sealed class ComparableWidth : IComparable<int>, IComparable<long>
		{
			public string Calls { get; private set; } = "";
			public int Number { get { Calls += "N"; return int.MaxValue; } }
			public ComparableWidth Host { get { Calls += "H"; return this; } }
			public int CompareTo(int other) { Calls += "I"; return 0.CompareTo(other); }
			public int CompareTo(long other) { Calls += "L"; return 0L.CompareTo(other); }
		}

		public sealed class LongOnly : IComparable<long>
		{
			public int CompareTo(long other) => 2147483648L.CompareTo(other);
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void ComparableSelectsTheIntegerWidthInSourceOrder(bool typed)
		{
			var host = new ComparableWidth();
			TestResult(Evaluate(typed, "a.Host < a.Number + 1, a.Number + 1 > a.Host, a.Host < a.Number + 0, a.Number + 0 > a.Host",
				host, 0), true, true, true, true);
			Assert.AreEqual("HNLNHLHNINHI", host.Calls);
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void LongComparableSupportsBothOperandOrders(bool typed)
			=> TestResult(Evaluate(typed, "a < 2147483649, 2147483649 > a, 2147483648 <= a, 1 < a",
				new LongOnly(), 0), true, true, true, true);

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void DecimalMixedWithLuaIntegerUsesDecimalOperators(bool typed)
			=> TestResult(Evaluate(typed, "a + 2, a / 2, a % 2, a // 2, 2 % a", -7m, 0), -5m, -3.5m, -1m, -4m, 2m);

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void OrderedUnsignedComparisonsKeepAllIntegerBits(bool typed)
			=> TestResult(Evaluate(typed, "a < 9007199254740993, 9007199254740993 <= a, -1 < b, b > 9223372036854775807",
				9007199254740992UL, 9223372036854775808UL), true, false, true, true);

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void OperatorsSeeCompactLuaIntegersOnEitherSide(bool typed)
			=> TestResult(Evaluate(typed, "a + 1, 1 + a, a + (b + 1), (b + 1) + a, a - 1, a - (b + 1)", new Width(), int.MaxValue),
				"int", "int", "long", "long", "Int32", "Int64");

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void CompareLuaIntegersWithComparableOnEitherSide(bool typed)
			=> TestResult(Evaluate(typed, "2 > a, 2 >= a, 2 < a, 2 <= a, a < 3, a > 1", new ControlStructures.CompareMe(2), 0),
				false, true, false, true, true, true);

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void ClrIntegersRetainWidthWithoutLuaOperands(bool typed)
		{
			TestResult(Evaluate(typed, "-a, a + a, a >> b, b << b, a / b, a % b", int.MinValue, 33),
				int.MinValue, 0, -1073741824, 66, -65075262, -2);
			TestResult(Evaluate(typed, "a + b, a / b, a % b", (short)-7, (short)2), -5, -3, -1);
			TestResult(Evaluate(typed, "a + b, a / b, a % b", -7L, 2), -5L, -3L, -1L);
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void LuaAndNarrowClrIntegersRetainLuaSemanticsAcrossOperations(bool typed)
		{
			foreach (var x in new object[] { (byte)2, (short)2, 2, new Number<int>(2), new Number<short>(2) })
				TestResult(Evaluate(typed, "(a + 1) / b, (1 + a) / b, (a - 9) % b, (a - 9) // b, (1 - a) >> 1", x, 2),
					1.5, 1.5, 1, -4, long.MaxValue);
			TestResult(Evaluate(typed, "a + 1, 1 + a, b + 1, 1 + b", int.MaxValue, 2L),
				2147483648L, 2147483648L, 3L, 3L);
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void MixedComparisonsDoNotRoundLuaIntegers(bool typed)
		{
			TestResult(Evaluate(typed, "9007199254740993 == a, a < 9007199254740993, 9007199254740993 <= a, b == 9007199254740993",
				9007199254740992.0, 9007199254740993L), false, true, false, true);
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void IntOperatorsWrapAndUseSignedShifts(bool typed)
		{
			var result = Evaluate(typed, "-a, ~a, a + a, a - b, a * b, a >> b, b << a, a | b, a & b, a ~ b",
				new Number<int>(int.MinValue), new Number<int>(1));
			TestResult(result, int.MinValue, int.MaxValue, 0, int.MaxValue, int.MinValue,
				-1073741824, 1, -2147483647, 0, -2147483647);
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void SmallOperandsPromoteBeforeDivisionAndRemainder(bool typed)
		{
			var result = Evaluate(typed, "-a, ~b, a + b, a / b, a % b, a // b, b ^ b",
				new Number<short>(-7), new Number<byte>(2));
			TestResult(result, 7, -3, -5, -3, -1, -4, 4.0);
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void UnsignedAndFloatingOperandsUseThePromotedType(bool typed)
		{
			var result = Evaluate(typed, "-a, ~a, a + b, b - a", new Number<uint>(5), 2);
			TestResult(result, -5L, ~5u, 7L, -3L);
			TestResult(Evaluate(typed, "-a, a / b", new Number<float>(1.5f), new Number<int>(2)), -1.5f, 0.75f);
			TestResult(Evaluate(typed, "a * b", new Number<double>(1.5), 2f), 3.0);
			TestResult(Evaluate(typed, "a + b", new Number<decimal>(1.5m), new Number<int>(2)), 3.5m);
			TestResult(Evaluate(typed, "-a, a / b, a // b, a % b", new Number<decimal>(-7), 2), 7m, -3.5m, -4m, -1m);
			TestResult(Evaluate(typed, "a + b, a >> b", new Number<uint>(5), (byte)2), 7u, 1u);
			TestResult(Evaluate(typed, "a + b, b + a", new Number<ulong>(5), (byte)2), 7UL, 7UL);
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void RightOperandOperatorTakesPrecedenceAfterWidening(bool typed)
			=> TestResult(Evaluate(typed, "a + b", new Number<int>(1), new Right()), 42);

		[TestMethod]
		public void ExplicitConversionsAndInvalidPromotionsAreRejected()
		{
			var x = new ExplicitOnly();
			foreach (var expression in new[] { "-a", "~a", "a + b", "b + a", "a ^ b" })
				Assert.ThrowsExactly<LuaRuntimeException>(() => Evaluate(false, expression, x, 2));
			Assert.ThrowsExactly<LuaRuntimeException>(() => Evaluate(false, "~a", new Number<float>(1), 2));
			Assert.ThrowsExactly<LuaRuntimeException>(() => Evaluate(false, "a + b", new Number<ulong>(1), -1));
			Assert.ThrowsExactly<LuaRuntimeException>(() => Evaluate(false, "-a", new Number<ulong>(1), 2));
			Assert.ThrowsExactly<LuaRuntimeException>(() => Evaluate(false, "a + b", new Number<decimal>(1), 2.0));
			Assert.ThrowsExactly<LuaRuntimeException>(() => Evaluate(false, "a << b", new Number<int>(1), 2L));
			Assert.ThrowsExactly<LuaRuntimeException>(() => Evaluate(false, "a & b", new Number<float>(1), 2));
		}
	}
}
