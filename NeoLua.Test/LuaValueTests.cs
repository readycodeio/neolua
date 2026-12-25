using System;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaValueTests
	{
		private delegate void Change<T>(ref T value);

		private static void WithAddress<T>(LuaReference slot, Change<T> body, bool isOut = false)
		{
			var address = LuaReference.Address(Expression.Constant(slot), typeof(T));
			var call = Expression.Lambda<Action>(Expression.Invoke(Expression.Constant(body), address)).Compile();
			var owner = slot.Enter(typeof(T), isOut);
			try { call(); }
			finally { slot.Exit(owner); }
		}

		[TestMethod]
		public void ScalarStorageFitsThreeMachineWordsOnX64()
		{
			if (IntPtr.Size == 8)
				Assert.AreEqual(24, Unsafe.SizeOf<LuaValue>());
		}

		[TestMethod]
		public void DynamicBindingUsesTheCurrentWidthUntilBorrowed()
		{
			var slot = new LuaReference(new LuaInteger(17), typeof(object), true);
			Assert.AreEqual(typeof(int), slot.BindingType);
			WithAddress(slot, (ref long value) =>
			{
				Assert.AreEqual(typeof(long), slot.BindingType);
				Assert.AreEqual(typeof(long), slot.StorageType);
				value = long.MaxValue;
			});
			Assert.AreEqual(typeof(object), slot.StorageType);
			Assert.AreEqual(typeof(long), slot.BindingType);
			Assert.AreEqual(new LuaInteger(long.MaxValue), slot.Value);
			slot.Value = new LuaInteger(12);
			Assert.AreEqual(typeof(int), slot.BindingType);
			slot.Value = 12L;
			Assert.AreEqual(typeof(long), slot.BindingType);
		}

		[TestMethod]
		public void NestedCallsShareAnIntegerUntilTheOuterCallExits()
		{
			var slot = new LuaReference(new LuaInteger(17), typeof(object), true);
			WithAddress(slot, (ref int first) =>
			{
				first++;
				Assert.AreEqual(new LuaInteger(18), slot.Value);
				WithAddress(slot, (ref int second) => second += 10);
				Assert.AreEqual(28, first);
				slot.Value = new LuaInteger(31);
				Assert.AreEqual(31, first);
				Assert.ThrowsExactly<LuaRuntimeException>(() => slot.Enter(typeof(float), false));
				var error = Assert.ThrowsExactly<LuaRuntimeException>(() => slot.Value = "bad");
				StringAssert.Contains(error.Message, "type-pinned");
				Assert.ThrowsExactly<LuaRuntimeException>(() => slot.Value = new LuaInteger(long.MaxValue));
				Assert.AreEqual(31, first);
			});
			Assert.AreEqual(new LuaInteger(31), slot.Value);
			slot.Value = "done";
			Assert.AreEqual("done", slot.Value);
		}

		[TestMethod]
		[DataRow(3L, typeof(int))]
		[DataRow(4f, typeof(int))]
		[DataRow(3.0, typeof(float))]
		[DataRow(3, typeof(decimal))]
		[DataRow(3, typeof(long))]
		public void BorrowingAClrScalarRequiresItsOwnType(object value, Type requested)
		{
			var slot = new LuaReference(value, typeof(object), true);
			Assert.ThrowsExactly<LuaRuntimeException>(() => slot.Enter(requested, false));
			Assert.AreEqual(value, slot.Value);
			Assert.AreEqual(value.GetType(), slot.BindingType);
		}

		[TestMethod]
		[DataRow(typeof(float))]
		[DataRow(typeof(double))]
		[DataRow(typeof(decimal))]
		[DataRow(typeof(object))]
		[DataRow(typeof(IConvertible))]
		public void ARefArgumentCannotEraseLuaIntegerProvenance(Type requested)
		{
			var slot = new LuaReference(new LuaInteger(3), typeof(object), true);
			Assert.ThrowsExactly<LuaRuntimeException>(() => slot.Enter(requested, false));
			Assert.AreEqual(new LuaInteger(3), slot.Value);
		}

		[TestMethod]
		public void CheckedAssignmentsAndOutputReplacementRemainAvailable()
		{
			var slot = new LuaReference(2m, typeof(object), true);
			Assert.ThrowsExactly<LuaRuntimeException>(() => slot.Enter(typeof(int), false));
			WithAddress(slot, (ref int value) =>
			{
				slot.Value = 3L;
				Assert.AreEqual(3, value);
			}, true);
			Assert.AreEqual(3, slot.Value);
		}

		[TestMethod]
		public void FailedConversionLeavesTheOriginalValueAndTypeIntact()
		{
			foreach (object value in new object[] { new LuaInteger(long.MaxValue), ulong.MaxValue, 0.25, null, "2", true })
			{
				var slot = new LuaReference(value, typeof(object), true);
				Assert.ThrowsExactly<LuaRuntimeException>(() => slot.Enter(typeof(int), false));
				Assert.AreEqual(value, slot.Value);
				WithAddress(slot, (ref int result) => result = 5, true);
				Assert.AreEqual(5, slot.Value);
			}
		}

		[TestMethod]
		public void AHostLongStaysAHostLongEvenWhenTheCallThrows()
		{
			var slot = new LuaReference(long.MaxValue, typeof(long), true);
			Assert.ThrowsExactly<InvalidOperationException>(() => WithAddress(slot, (ref long value) =>
			{
				value--;
				throw new InvalidOperationException();
			}));
			Assert.AreEqual(long.MaxValue - 1, slot.Value);
			Assert.ThrowsExactly<LuaRuntimeException>(() => slot.Enter(typeof(int), true));
		}

		[TestMethod]
		public void ExactStructAddressPreservesIdentityAndOutReplacesASnapshot()
		{
			object original = new StructRefTests.Point(3);
			var slot = new LuaReference(original, typeof(object), false);
			WithAddress(slot, (ref StructRefTests.Point p) => p.X++);
			Assert.AreSame(original, slot.Value);
			Assert.AreEqual(4, ((StructRefTests.Point)original).X);
			Assert.ThrowsExactly<LuaRuntimeException>(() => slot.Enter(typeof(StructRefTests.Point), true));

			var snapshot = LuaStruct.Box(new StructRefTests.Point(8));
			var output = new LuaReference(snapshot, typeof(object), true);
			Assert.ThrowsExactly<LuaRuntimeException>(() => output.Enter(typeof(StructRefTests.Point), false));
			Assert.ThrowsExactly<LuaRuntimeException>(() => output.Enter(typeof(object), false));
			WithAddress(output, (ref StructRefTests.Point p) => p.X = 12, true);
			Assert.AreEqual(8, ((StructRefTests.Point)snapshot).X);
			Assert.AreEqual(12, ((StructRefTests.Point)output.Value).X);
			Assert.IsTrue(LuaStruct.IsSnapshot(output.Value));
		}

		[TestMethod]
		public void ClassReferencesSeeCompatibleAssignmentsInBothDirections()
		{
			var slot = new LuaReference("initial", typeof(object), true);
			WithAddress(slot, (ref string value) =>
			{
				value = "from CLR";
				Assert.AreEqual("from CLR", slot.Value);
				slot.Value = "from Lua";
				Assert.AreEqual("from Lua", value);
				Assert.ThrowsExactly<LuaRuntimeException>(() => slot.Value = 5);
			});
			Assert.AreEqual("from Lua", slot.Value);
		}

		[TestMethod]
		public void FailedArgumentSetupRestoresTheOriginalBinding()
		{
			var snapshot = LuaStruct.Box(new StructRefTests.Point(8));
			var output = new LuaReference(snapshot, typeof(object), true);
			var owner = output.Enter(typeof(StructRefTests.Point), true);
			output.Abort(output.Enter(typeof(StructRefTests.Point), true));
			Assert.AreNotSame(snapshot, output.Value);
			output.Abort(owner);
			Assert.AreSame(snapshot, output.Value);

			var scalar = new LuaReference(new LuaInteger(12), typeof(object), true);
			scalar.Abort(scalar.Enter(typeof(int), false));
			Assert.AreEqual(new LuaInteger(12), scalar.Value);
			scalar.Value = "released";
			Assert.AreEqual("released", scalar.Value);
		}

		private struct CustomBox : IStrongBox
		{
			public object Value { get; set; }
		}

		[TestMethod]
		public void AHostStructImplementingIStrongBoxKeepsItsOwnIdentity()
		{
			object original = new CustomBox { Value = 1 };
			var slot = new LuaReference(original, typeof(object), true);
			WithAddress(slot, (ref CustomBox box) =>
			{
				Assert.AreSame(original, slot.Value);
				box.Value = 2;
			});
			Assert.AreSame(original, slot.Value);
			Assert.AreEqual(2, ((CustomBox)original).Value);
		}

		[TestMethod]
		public void AllScalarWidthsPreserveTheClrTypeAndValue()
		{
			static void Check<T>(T before, T after)
			{
				var slot = new LuaReference(before, typeof(T), true);
				WithAddress(slot, (ref T field) =>
				{
					Assert.AreEqual(before, field);
					field = after;
					Assert.AreEqual(after, slot.Value);
				});
				Assert.AreEqual(after, slot.Value);
			}
			Check(true, false);
			Check('a', 'z');
			Check(sbyte.MinValue, sbyte.MaxValue);
			Check(byte.MinValue, byte.MaxValue);
			Check(short.MinValue, short.MaxValue);
			Check(ushort.MinValue, ushort.MaxValue);
			Check(int.MinValue, int.MaxValue);
			Check(uint.MinValue, uint.MaxValue);
			Check(long.MinValue, long.MaxValue);
			Check(ulong.MinValue, ulong.MaxValue);
			Check(0.5f, float.MaxValue);
			Check(0.5, double.MaxValue);
			Check(0.5m, decimal.MaxValue);
		}

		[TestMethod]
		public void NumericTemporariesCannotBeBorrowed()
		{
			var slot = new LuaReference(2, typeof(object), false);
			Assert.ThrowsExactly<LuaRuntimeException>(() => slot.Enter(typeof(int), false));
		}
	}
}
