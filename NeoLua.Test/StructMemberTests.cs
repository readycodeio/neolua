using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class StructMemberTests
	{
		public interface ICounter
		{
			void Reset();
			int Read();
		}

		public struct Counter : ICounter
		{
			public int Value;
			public int Property { get => ++Value; set => Value = value; }
			public int this[int delta] { get => Value += delta; set => Value = value + delta; }
			public void Increment() => Value++;
			public int GetValue() => Value;
			public readonly int ReadValue() => Value;
			public void Add(int delta) => Value += delta;
			public readonly int Add() => Value;
			void ICounter.Reset() => Value = 7;
			readonly int ICounter.Read() => Value;
			public event Action Changed;
			public readonly bool HasHandler => Changed != null;
		}

		public readonly struct Handle(int[] data)
		{
			public int Value { get => data[0]; set => data[0] = value; }
			public int this[int i] { get => data[i]; set => data[i] = value; }
			public void Increment() => data[0]++;
		}

		[TestMethod]
		[DataRow("c.Value = 7", "Value")]
		[DataRow("c.Property = 7", "Property")]
		[DataRow("c[1] = 6", "Item")]
		[DataRow("c:set_Item(1, 6)", "Item")]
		[DataRow("c:Increment()", "Increment")]
		[DataRow("c:GetValue()", "GetValue")]
		[DataRow("cast(LuaDLR.Test.StructMemberTests.ICounter, c):Reset()", "Reset")]
		[DataRow("local f = c.Increment; f(c)", "Increment")]
		[DataRow("local f = c.Add; f(c, 1)", "Add")]
		[DataRow("local f = bound.Increment.Delegate; f()", "Increment")]
		[DataRow("local f = bound.Increment:CreateDelegate(actionType); f()", "Increment")]
		[DataRow("call(bound.Increment)", "Increment")]
		[DataRow("callAdd(bound.Add)", "Add")]
		[DataRow("c.Changed = handler", "Changed")]
		[DataRow("c.Changed:add(handler)", "Changed")]
		public void MixedReceiversCheckPermissionsOnEveryUse(string operation, string member)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			object writable = new Counter { Value = 6 };
			var snapshot = LuaStruct.Box(new Counter { Value = 6 });
			env["writable"] = writable;
			env["snapshot"] = snapshot;
			// Closed struct delegates require a host-bound method.
			static LuaTable Bind(object receiver) => new LuaTable
			{
				["Increment"] = new LuaMethod(receiver, typeof(Counter).GetMethod(nameof(Counter.Increment))),
				["Add"] = new LuaOverloadedMethod(receiver, new[]
				{
					typeof(Counter).GetMethod(nameof(Counter.Add), Type.EmptyTypes),
					typeof(Counter).GetMethod(nameof(Counter.Add), new[] { typeof(int) })
				})
			};
			env["snapshotMethods"] = Bind(snapshot);
			env["writableMethods"] = Bind(writable);
			env["actionType"] = typeof(Action);
			env["handler"] = new Action(() => { });
			env["call"] = new Action<Action>(a => a());
			env["callAdd"] = new Action<Action<int>>(a => a(1));

			var result = env.DoChunk($"""
				local function run(c, bound) {operation} end
				local first, message = pcall(run, snapshot, snapshotMethods)
				local ok, problem = pcall(run, writable, writableMethods)
				local last = pcall(run, snapshot, snapshotMethods)
				return first, message, ok, problem, last
				""", "members.lua");

			Assert.AreEqual(6, ((Counter)snapshot).Value);
			Assert.IsFalse(((Counter)snapshot).HasHandler);
			Assert.AreEqual(false, result[0]);
			Assert.IsInstanceOfType<string>(result[1]);
			StringAssert.Contains((string)result[1], member);
			Assert.AreEqual(true, result[2], result[3]?.ToString());
			Assert.AreEqual(false, result[4]);
			if (member == "Changed")
				Assert.IsTrue(((Counter)writable).HasHandler);
			else if (member != "GetValue")
				Assert.AreEqual(7, ((Counter)writable).Value);
		}

		[TestMethod]
		[DataRow("c.Value = 7", "Value")]
		[DataRow("c.Property = 7", "Property")]
		[DataRow("c[1] = 6", "Item")]
		[DataRow("c:Increment()", "Increment")]
		[DataRow("local f = c.Increment; f(c)", "Increment")]
		public void TypedValuesRejectEditsOnlyWhenExecuted(string operation, string member)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["value"] = LuaStruct.Box(new Counter { Value = 6 });
			var result = env.DoChunk($"""
				local c : LuaDLR.Test.StructMemberTests.Counter = value
				local ok, message = pcall(function() {operation} end)
				return ok, message, c.Value
				""", "typed.lua");
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains((string)result[1], member);
			Assert.AreEqual(6, result[2]);
		}

		[TestMethod]
		[DataRow("local c = value")]
		[DataRow("local c : LuaDLR.Test.StructMemberTests.Counter = value")]
		public void GettersCanMutateOnlyADefensiveCopy(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var value = LuaStruct.Box(new Counter { Value = 6 });
			env["value"] = value;
			var result = env.DoChunk($"""
				{declaration}
				local p = c.Property
				local i = c[2]
				local f = c.ReadValue
				return p, i, c:ReadValue(), f(c), c:Add()
				""", "getters.lua");

			Assert.AreEqual(7, result[0]);
			Assert.AreEqual(8, result[1]);
			Assert.AreEqual(6, result[2]);
			Assert.AreEqual(6, result[3]);
			Assert.AreEqual(6, result[4]);
			Assert.AreEqual(6, ((Counter)value).Value);
		}

		[TestMethod]
		public void SelectedOverloadsCannotShareTheWrongPermission()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var value = LuaStruct.Box(new Counter { Value = 6 });
			env["read"] = new LuaMethod(value, typeof(Counter).GetMethod(nameof(Counter.Add), Type.EmptyTypes));
			env["edit"] = new LuaMethod(value, typeof(Counter).GetMethod(nameof(Counter.Add), new[] { typeof(int) }));

			var result = env.DoChunk("""
				local function invoke(f) return f(1) end
				local n = invoke(read)
				local ok, message = pcall(invoke, edit)
				return n, ok, message
				""", "overloads.lua");

			Assert.AreEqual(6, result[0]);
			Assert.AreEqual(false, result[1]);
			StringAssert.Contains((string)result[2], "Add");
			Assert.AreEqual(6, ((Counter)value).Value);
		}

		[TestMethod]
		[DataRow("c.Reset.Delegate")]
		[DataRow("asAction(c.Reset)")]
		public void OpenInterfaceDelegateChecksEachSuppliedReceiver(string conversion)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["asAction"] = new Func<Action<ICounter>, Action<ICounter>>(action => action);
			object writable = new Counter { Value = 6 };
			var snapshot = LuaStruct.Box(new Counter { Value = 6 });
			env["value"] = writable;
			var result = env.DoChunk($"""
				local c : LuaDLR.Test.StructMemberTests.ICounter = value
				return {conversion}, c.Read.Delegate
				""", "interface.lua");
			var reset = (Action<ICounter>)result[0];
			var read = (Func<ICounter, int>)result[1];
			Assert.ThrowsExactly<LuaRuntimeException>(() => reset((ICounter)snapshot));
			reset((ICounter)writable);
			Assert.ThrowsExactly<LuaRuntimeException>(() => reset((ICounter)snapshot));
			Assert.AreEqual(6, read((ICounter)snapshot));
			Assert.AreEqual(7, read((ICounter)writable));
		}

		[TestMethod]
		public void TypedInterfaceDispatchUsesTheImplementingMembers()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var value = LuaStruct.Box(new Counter { Value = 6 });
			env["value"] = value;
			var result = env.DoChunk("""
				local c : LuaDLR.Test.StructMemberTests.ICounter = value
				local ok, message = pcall(function() c:Reset() end)
				return ok, message, c:Read()
				""", "interface.lua");
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains((string)result[1], "Reset");
			Assert.AreEqual(6, result[2]);
			Assert.AreEqual(6, ((Counter)value).Value);
		}

		[TestMethod]
		public void TypedInterfaceDispatchPreservesWritableBoxes()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			object value = new Counter { Value = 6 };
			env["value"] = value;
			var result = env.DoChunk("""
				local c : LuaDLR.Test.StructMemberTests.ICounter = value
				c:Reset()
				return c, c:Read()
				""", "interface.lua");
			Assert.AreSame(value, result[0]);
			Assert.AreEqual(7, result[1]);
			Assert.AreEqual(7, ((Counter)value).Value);
		}

		[TestMethod]
		public void ExplicitReadonlyInterfaceImplementationRemainsCallable()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["c"] = LuaStruct.Box(new Counter { Value = 6 });
			TestHelper.TestResult(env.DoChunk("""
				local typed : LuaDLR.Test.StructMemberTests.ICounter = c
				local read = typed.Read
				return c.Read, c.Reset, read(typed)
				""", "read.lua"), null, null, 6);
		}

		[TestMethod]
		[DataRow("local h = handle")]
		[DataRow("local h : LuaDLR.Test.StructMemberTests.Handle = handle")]
		public void ReadonlyHandleCanWriteThroughItsReferent(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var data = new[] { 1, 2 };
			env["handle"] = LuaStruct.Box(new Handle(data));
			env.DoChunk($"{declaration}; h.Value = 6; h[1] = 8; h:Increment()", "handle.lua");
			CollectionAssert.AreEqual(new[] { 7, 8 }, data);
		}
	}
}
