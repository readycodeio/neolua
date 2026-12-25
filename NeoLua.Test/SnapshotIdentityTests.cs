using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class SnapshotIdentityTests
	{
		public struct Point
		{
			public int X;
			public override bool Equals(object obj) => obj is Point p && X == p.X;
			public override int GetHashCode() => X;
			// Prove that the CLR value contract wins over overloaded operators.
			public static bool operator ==(Point a, Point b) => false;
			public static bool operator !=(Point a, Point b) => true;
		}

		public interface IMutable
		{
			void Increment();
		}

		public struct MutatingValue : IMutable, IEquatable<Point>, IComparable
		{
			public int X;
			public void Increment() => X++;
			public int CompareTo(object obj)
			{
				Increment();
				((IMutable)obj).Increment();
				return 0;
			}
			public bool Equals(Point other)
			{
				Increment();
				return false;
			}

			public override bool Equals(object obj)
			{
				Increment();
				if (obj is not IMutable other)
					return false;
				other.Increment();
				return true;
			}

			public override int GetHashCode()
			{
				Increment();
				return 0;
			}

			public override string ToString()
			{
				Increment();
				return "value";
			}
		}

		public sealed class MutatingReference
		{
			public override bool Equals(object obj)
			{
				if (obj is IMutable other)
					other.Increment();
				return ReferenceEquals(this, obj);
			}

			public override int GetHashCode() => base.GetHashCode();
		}

		public sealed class Host : IEquatable<IMutable>
		{
			public bool Equals(IMutable other)
			{
				other.Increment();
				return false;
			}

			public MutatingValue Value => new MutatingValue { X = 1 };
			public Point Position => new Point { X = 1 };
			public Point Field = new Point { X = 1 };
			public readonly Point Fixed = new Point { X = 1 };
			public Point First => Array[0];
			public Point this[int index] => Position;
			public Point Read() => Position;
			public object Box { get; } = new Point { X = 1 };
			public Point[] Array { get; } = new[] { new Point { X = 1 } };
		}

		[TestMethod]
		[DataRow("assert(rawequal(a, b))")]
		[DataRow("assert(a == b)")]
		[DataRow("assert(a <= b)")]
		[DataRow("assert(a ~= h.Position)")]
		[DataRow("assert(h ~= a)")]
		[DataRow("assert(a ~= refValue)")]
		[DataRow("assert(refValue ~= a)")]
		[DataRow("local t = { slot = a }; t.slot = refValue")]
		[DataRow("local t = {[a] = 3}; assert(t[a] == 3 and t[b] == 3)")]
		[DataRow("assert(tostring(a) == 'value')")]
		public void ImplicitCallsProtectBothSnapshots(string operation)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["h"] = new Host();
			env["refValue"] = new MutatingReference();
			var result = env.DoChunk($"""
				local a, b = h.Value, h.Value
				{operation}
				return a.X, b.X
				""", "implicit.lua");
			CollectionAssert.AreEqual(new object[] { 1, 1 }, result.Values);
		}

		[TestMethod]
		public void FormattingAnErrorPreservesTheRaisedSnapshot()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["h"] = new Host();
			var error = Assert.ThrowsExactly<LuaRuntimeException>(() => env.DoChunk("error(h.Value)", "error.lua"));
			Assert.AreEqual("value", error.Message);
			Assert.AreEqual(1, ((MutatingValue)error.ErrorObject).X);
		}

		[TestMethod]
		public void ImplicitCallsKeepWritableBoxIdentityAndMutations()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["h"] = new Host();
			var result = env.DoChunk("""
				local a, b = clone(h.Value), h.Value
				local t = {[a] = 3}
				assert(a == a and not rawequal(a, b))
				assert(a == b and b == a and tostring(a) == 'value')
				return t[a], t[b], a.X, b.X
				""", "implicit-box.lua");
			CollectionAssert.AreEqual(new object[] { 3, null, 4, 1 }, result.Values);
		}

		[TestMethod]
		[DataRow("h.Field")]
		[DataRow("h.Array[0]")]
		public void MutableLocationsCanBeAliasedButCannotEnterLuaTables(string source)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["h"] = host;
			var result = env.DoChunk($$"""
				local p = {{source}}
				local q = p
				q.X = 7
				local ok, err = pcall(function() local t = { value = {{source}} } end)
				return p.X, ok, err
				""", "locations.lua");
			Assert.AreEqual(3, result.Count);
			Assert.AreEqual(7, result[0]);
			Assert.AreEqual(false, result[1]);
			StringAssert.Contains((string)result[2], "scoped borrow");
			Assert.AreEqual(7, source == "h.Field" ? host.Field.X : host.Array[0].X);
		}

		[TestMethod]
		[DataRow("h.Position")]
		[DataRow("h.Fixed")]
		[DataRow("h[0]")]
		[DataRow("h:Read()")]
		[DataRow("h.First")]
		public void ValuesKeepTheirKindAcrossLuaSlots(string source)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["h"] = host;
			var result = env.DoChunk($$"""
				local function id(...) return ... end
				local p = {{source}}
				local t = { value = p }
				local ok, copy = pcall(id, t.value)
				assert(ok)
				return rawequal(copy, h.Position), rawequal(copy, h.Box),
					rawequal(copy, clone(copy)), rawequal(h.Box, h.Box)
				""", "values.lua");
			CollectionAssert.AreEqual(new object[] { true, false, false, true }, result.Values);
		}

		[TestMethod]
		public void OrdinaryEqualityUsesEqualsEvenWithOverloadedOperators()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["h"] = new Host();
			var result = env.DoChunk("""
				local p, b = h.Position, h.Box
				local same = p == b and b == p and p == clone(p)
				b.X = 7
				return same, p ~= b, b ~= p
				""", "ordinary.lua");
			CollectionAssert.AreEqual(new object[] { true, true, true }, result.Values);
		}

		[TestMethod]
		public void AnnotatingAnAliasPreservesStorageAcrossReassignment()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["h"] = host;
			var result = env.DoChunk("""
				local edit = clone(h.Position)
				local typed : LuaDLR.Test.SnapshotIdentityTests.Point = edit
				local function replace() typed = h.Box end
				local before = typed
				replace()
				return edit, before, typed
				""", "alias.lua");
			Assert.IsTrue(ReferenceEquals(result[0], result[1]));
			Assert.IsTrue(ReferenceEquals(host.Box, result[2]));
		}

		[TestMethod]
		public void FunctionDeclarationChecksAnExistingAnnotatedLocal()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["h"] = new Host();
			var result = env.DoChunk("""
				local typed : LuaDLR.Test.SnapshotIdentityTests.Point = h.Position
				local ok = pcall(function() function typed() end end)
				return ok, typed.X
				""", "function.lua");
			CollectionAssert.AreEqual(new object[] { false, 1 }, result.Values);
		}

		[TestMethod]
		public void AnnotatedLocalStillChecksTheDeclaredType()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["h"] = new Host();
			var result = env.DoChunk("""
				local typed : LuaDLR.Test.SnapshotIdentityTests.Point = h.Position
				local ok = pcall(function() typed = h end)
				return ok, typed.X
				""", "type.lua");
			CollectionAssert.AreEqual(new object[] { false, 1 }, result.Values);
		}

		[TestMethod]
		public void StaticallyTypedResultCannotGainWriteAccessThroughAnInterface()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new CounterHost();
			var result = env.DoChunk("""
				local h : LuaDLR.Test.SnapshotIdentityTests.CounterHost = host
				local c : LuaDLR.Test.StructMemberTests.ICounter = h.Counter
				local ok = pcall(function() c:Reset() end)
				return ok, c:Read()
				""", "interface.lua");
			CollectionAssert.AreEqual(new object[] { false, 6 }, result.Values);
		}

		public sealed class CounterHost
		{
			public StructMemberTests.Counter Counter => new StructMemberTests.Counter { Value = 6 };
		}

		[TestMethod]
		[DataRow("local function f(x : LuaDLR.Test.SnapshotIdentityTests.Point) return x end")]
		[DataRow("local function f(x) : LuaDLR.Test.SnapshotIdentityTests.Point if x then return x end end")]
		[DataRow("local function f(x : LuaDLR.Test.SnapshotIdentityTests.Point) : LuaDLR.Test.SnapshotIdentityTests.Point return x end")]
		public void AnnotatedLuaFunctionsPreserveEditAliases(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["h"] = new Host();
			var result = env.DoChunk($$"""
				{{declaration}}
				local edit = clone(h.Position)
				local alias = f(edit)
				alias.X = 7
				local readonly = f(h.Position)
				local ok = pcall(function() readonly.X = 8 end)
				return rawequal(edit, alias), edit.X, ok, readonly.X
				""", "alias.lua");
			CollectionAssert.AreEqual(new object[] { true, 7, false, 1 }, result.Values);
		}

		[TestMethod]
		public void TypedClrCallbackStillAcceptsLuaFunctionWithStructSignature()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["apply"] = new Func<Func<Point, Point>, int>(f => f(new Point { X = 5 }).X);
			var result = env.DoChunk("""
				local function f(x : LuaDLR.Test.SnapshotIdentityTests.Point) : LuaDLR.Test.SnapshotIdentityTests.Point
					local edit = clone(x)
					edit.X = edit.X + 2
					return edit
				end
				return apply(f)
				""", "callback.lua");
			Assert.AreEqual(7, result[0]);
		}

		[TestMethod]
		[DataRow("for i, v : LuaDLR.Test.SnapshotIdentityTests.Point in ipairs({edit}) do")]
		[DataRow("for v : LuaDLR.Test.SnapshotIdentityTests.Point in pairs({[edit]=true}) do")]
		[DataRow("for v : LuaDLR.Test.SnapshotIdentityTests.Point in items do")]
		public void AnnotatingALoopVariablePreservesAliases(string loop)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["h"] = host;
			env["items"] = new[] { host.Box };
			var result = env.DoChunk($$"""
				local edit = h.Box
				{{loop}}
					v.X = 8
					return rawequal(edit, v), edit.X
				end
				""", "loop.lua");
			CollectionAssert.AreEqual(new object[] { true, 8 }, result.Values);
		}

		[TestMethod]
		public void AnonymousFunctionRetainsLargeArity()
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk("""
				local f = function(a,b,c,d,e,f,g,h,i,j,k,l,m,n,o,p,q) return q end
				return f(1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17)
				""", "arity.lua");
			Assert.AreEqual(17, result[0]);
		}

		[TestMethod]
		public void TypedFunctionAndHostDelegateAtTheSameCallSiteRespectTheirBoundaries()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["h"] = new Host();
			env["hostId"] = new Func<Point, Point>(x => x);
			var result = env.DoChunk("""
				local function id(p : LuaDLR.Test.SnapshotIdentityTests.Point) : LuaDLR.Test.SnapshotIdentityTests.Point
					return p
				end
				local function run(f, p) return f(p) end
				local x = clone(h.Position)
				local a = run(id, x)
				local b = run(hostId, x)
				local c = run(id, x)
				local ok = pcall(function() b.X = 42 end)
				return rawequal(a,x), rawequal(b,x), rawequal(c,x), ok
				""", "mixed.lua");
			CollectionAssert.AreEqual(new object[] { true, false, true, false }, result.Values);
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void ForeachProtectsByValueElements(bool list)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["items"] = list ? new List<Point>(host.Array) : host.Array;
			env["h"] = host;
			var result = env.DoChunk("""
				for p : LuaDLR.Test.SnapshotIdentityTests.Point in items do
					local ok = pcall(function() p.X = 7 end)
					return ok, p.X, rawequal(p, h.Position)
				end
				""", "elements.lua");
			CollectionAssert.AreEqual(new object[] { false, 1, true }, result.Values);
		}

		// The nongeneric IEnumerator contract permits returning an existing host box.
		public sealed class CachedItems : IEnumerable<Point>
		{
			public object Box { get; } = new Point { X = 1 };
			public IEnumerator<Point> GetEnumerator() { yield return (Point)Box; }
			System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
			{
				yield return Box;
				yield return Box;
			}
		}

		[TestMethod]
		public void ForeachNeverMarksAHostOwnedEnumeratorBox()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var items = new CachedItems();
			env["items"] = items;
			var result = env.DoChunk("""
				local count = 0
				for p in items do
					count = count + 1
					assert(not rawequal(p, items.Box))
				end
				items.Box.X = 9
				return count
				""", "cached.lua");
			Assert.AreEqual(2, result[0]);
			Assert.AreEqual(9, ((Point)items.Box).X);
		}

		public sealed class Sink
		{
			public int Calls;
			public void Touch(StructMemberTests.ICounter item) { Calls++; item.Reset(); }
			public void TouchValue(ValueType item) { Calls++; ((StructMemberTests.ICounter)item).Reset(); }
			public void Many(params StructMemberTests.ICounter[] items) => Touch(items[0]);
			public string Select(StructMemberTests.ICounter item) => "interface";
			public string Select(StructMemberTests.Counter item) => "value";
		}

		[TestMethod]
		[DataRow("Touch")]
		[DataRow("TouchValue")]
		[DataRow("Many")]
		public void ClrBoxAccessRequiresAnExplicitClone(string method)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var sink = new Sink();
			env["sink"] = sink;
			env["h"] = new CounterHost();
			var result = env.DoChunk($$"""
				local a = h.Counter
				local function send(x) sink:{{method}}(x) end
				local ok, message = pcall(send, a)
				local b = clone(a)
				send(b)
				return ok, type(message), a.Value, b.Value
				""", "interface.lua");
			Assert.AreEqual(1, sink.Calls);
			CollectionAssert.AreEqual(new object[] { false, "string", 6, 7 }, result.Values);
		}

		[TestMethod]
		public void ExactValueOverloadPrecedesInterface()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["sink"] = new Sink();
			env["h"] = new CounterHost();
			Assert.AreEqual("value", env.DoChunk("return sink:Select(h.Counter)", "select.lua")[0]);
		}

		public sealed class Overloads
		{
			public string Selection { get; }
			public Overloads(object o) => Selection = "object";
			public Overloads(Point p) => Selection = "point";
			public static string Accept(object o) => "object";
			public static string Accept(Point p) => "point";
			public static string Infer<T>(T value) => typeof(T).Name;
		}

		[TestMethod]
		[DataRow("H.Accept(p)", "point")]
		[DataRow("H.Infer(p)", "Point")]
		[DataRow("H(p).Selection", "point")]
		public void ConstantTypeCallsUseActualStructArgument(string call, string expected)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["h"] = new Host();
			var result = env.DoChunk($$"""
				local H <const> = clr.LuaDLR.Test.SnapshotIdentityTests.Overloads
				local p = h.Position
				return {{call}}
				""", "overloads.lua");
			Assert.AreEqual(expected, result[0]);
		}

		[TestMethod]
		public void NamedChunkArgumentRetainsHostBox()
		{
			using var lua = new Lua();
			object boxed = new Point { X = 2 };
			var result = lua.CreateEnvironment().DoChunk("return p", "named.lua",
				new KeyValuePair<string, object>("p", boxed));
			Assert.AreSame(boxed, result[0]);
		}

		[TestMethod]
		public void ReplacingEqualValuesPreservesTheNewIdentity()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["h"] = host;
			var result = env.DoChunk("""
				local t = { value = h.Position }
				t.value = h.Box
				local before = t.value
				t.value = clone(h.Box)
				return before, t.value
				""", "slots.lua");
			Assert.AreSame(host.Box, result[0]);
			Assert.AreNotSame(host.Box, result[1]);
		}

		[TestMethod]
		public void IdentityKeySurvivesMutationRemovalAndNext()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["h"] = new Host();
			var result = env.DoChunk("""
				local key, other = h.Box, clone(h.Box)
				local t = {[key] = 3, [other] = 4, [h.Position] = 5}
				key.X = 7
				local v = rawget(t, key)
				rawset(t, key, nil)
				local ok = pcall(next, t, key)
				return v, t[other], t[h.Position], ok, rawget(t, key)
				""", "keys.lua");
			CollectionAssert.AreEqual(new object[] { 3, 4, 5, true, null }, result.Values);
		}
	}
}
