using System;
using System.Linq.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class NativeViewTests
	{
		public ref struct View
		{
			public readonly ref int Slot;
			public View(ref int value) => Slot = ref value;
			public readonly int Value { get => Slot; set => Slot = value; }
			public readonly int Read() => Slot;
			public ref int Reference => ref Slot;
			public ref int GetReference() => ref Slot;
			public int Local;
			public void Increment() => Local++;
			public void Add(int amount) => Local += amount;
			public int Next => ++Local;
			public int this[int index] => Local += index;
		}

		[TestMethod]
		[DataRow("return function() return v.Value end")]
		[DataRow("local copy : V = v; return function() copy.Value = 2 end")]
		[DataRow("local copy = v; return function() copy.Value = 2 end")]
		[DataRow("local copy, other = v, 3; return function() return copy.Value end")]
		[DataRow("local copy = v; do local inner = v; copy = inner end")]
		[DataRow("local copy : V = v; do local inner : V = v; copy = inner end")]
		[DataRow("local function escape() : V return v end")]
		[DataRow("local list : System.Collections.Generic.List[V]")]
		[DataRow("local array : V[]")]
		[DataRow("local uninitialized : V")]
		[DataRow("for i = v, 4 do end")]
		[DataRow("for i : V = 1, 4 do end")]
		public void InvalidStorageIsDiagnosedBeforeCompilation(string code)
		{
			using var lua = new Lua();
			var e = Assert.ThrowsExactly<LuaParseException>(() => lua.CreateLambda<Func<View, LuaResult>>(
				"scope.lua", "local V <const> = clr.LuaDLR.Test.NativeViewTests.View\n" + code, "v"));
			Assert.AreEqual(2, e.Line);
			StringAssert.Contains(e.Message.ToLowerInvariant(), "view");
		}

		[TestMethod]
		[DataRow("return V[]")]
		[DataRow("local A <const> = V[]; return A")]
		[DataRow("local F <const> = clr.System.Func[V, clr.System.Int32]; return F")]
		[DataRow("return V[2]")]
		[DataRow("return clr.System.Collections.Generic.List[V]")]
		[DataRow("return clr.System.Func[V, clr.System.Int32]")]
		[DataRow("local v : V = V(); return v.Value")]
		[DataRow("local v : V = V(1); return v.Value")]
		public void RuntimeTypeOperationsReportScopedViewErrors(string operation)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var result = env.DoChunk($$"""
				local V <const> = clr.LuaDLR.Test.NativeViewTests.View
				return pcall(function() {{operation}} end)
				""", "type.lua");
			Assert.AreEqual(2, result.Count);
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains((string)result[1], "scoped view");
			Assert.IsFalse(((string)result[1]).Contains("LuaDLR"));
		}

		public readonly ref struct Initialized
		{
			public Initialized() : this(5) { }
			public Initialized(int value) => Value = value;
			public int Value { get; }
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void ExplicitConstructorsCanInitializeViews(bool debug)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var chunk = lua.CompileChunk("""
				local V <const> = clr.LuaDLR.Test.NativeViewTests.Initialized
				local first : V = V()
				local seed = 7
				local second : V = V(seed)
				return first.Value, second.Value
				""", "construct.lua", debug ? new LuaCompileOptions { DebugEngine = new ExpressionDebugger() } : null);
			var result = env.DoChunk(chunk);
			Assert.AreEqual(2, result.Count);
			Assert.AreEqual(5, result[0]);
			Assert.AreEqual(7, result[1]);
		}

		[TestMethod]
		[DataRow("M.AsSpan('abc')[0]")]
		[DataRow("v.Reference")]
		[DataRow("v:Reference()")]
		[DataRow("v.Slot")]
		[DataRow("v:Slot()")]
		[DataRow("v:GetReference()")]
		public void RefReturnsAreDiagnosedAtTheScriptLocation(string expression)
		{
			using var lua = new Lua();
			var e = Assert.ThrowsExactly<LuaParseException>(() => lua.CreateLambda<Func<View, LuaResult>>(
				"index.lua", "local M <const> = clr.System.MemoryExtensions\nreturn " + expression, "v"));
			Assert.AreEqual(2, e.Line);
			StringAssert.Contains(e.Message, "reference");
		}

		[TestMethod]
		public void DynamicTypeChecksUseTheCurrentTypeAtSharedCallSites()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var result = env.DoChunk("""
				local V <const> = clr.LuaDLR.Test.NativeViewTests.View
				local function array(t) return t[] end
				local function list(t) return clr.System.Collections.Generic.List[t] end
				local n = clr.System.Int32
				local a = pcall(array, n)
				local b = pcall(list, n)
				local c = pcall(array, V)
				local d = pcall(list, V)
				return a, b, c, d, pcall(array, n)
				""", "shared.lua");
			Assert.AreEqual(6, result.Count);
			Assert.AreEqual(true, result[0]);
			Assert.AreEqual(true, result[1]);
			Assert.AreEqual(false, result[2]);
			Assert.AreEqual(false, result[3]);
			Assert.AreEqual(true, result[4]);
			Assert.AreEqual(typeof(int[]), ((LuaType)result[5]).Type);
		}

		[TestMethod]
		public void ConstViewKeepsItsLinkedSetterAndRejectsRebinding()
		{
			using var lua = new Lua();
			const string declaration = """
				local V <const> = clr.LuaDLR.Test.NativeViewTests.View
				local copy : V <const> = view

				""";
			var run = lua.CreateLambda<Apply>("setter.lua", declaration + "copy.Value = 8; return view.Value");
			int row = 2;
			Assert.AreEqual(8, run(new View(ref row)));
			Assert.AreEqual(8, row);

			var e = Assert.ThrowsExactly<LuaParseException>(() =>
				lua.CreateLambda<Apply>("rebind.lua", declaration + "do copy = view end; return 0"));
			StringAssert.Contains(e.Message, "const variable 'copy'");
		}

		[TestMethod]
		public void CannotReturnAViewFromAHostLambda()
		{
			using var lua = new Lua();
			var e = Assert.ThrowsExactly<LuaParseException>(() =>
				lua.CreateLambda<Func<View, View>>("scope.lua", "return v", "v"));
			Assert.AreEqual(1, e.Line);
			StringAssert.Contains(e.Message.ToLowerInvariant(), "view");
		}

		[TestMethod]
		public void SavedMethodDoesNotCaptureAStackOnlyReceiver()
		{
			using var lua = new Lua();
			var read = lua.CreateLambda<Func<View, LuaResult>>("method.lua", "return v.Read", "v");
			int row = 10;
			var method = (LuaMethod)read(new View(ref row))[0];
			Assert.IsNull(method.Instance);
			Assert.AreEqual(typeof(View).GetMethod(nameof(View.Read)), method.Method);
			var env = lua.CreateEnvironment();
			env["read"] = method;
			Assert.AreEqual(false, env.DoChunk("return pcall(read)", "missing.lua")[0]);
		}

		[TestMethod]
		[DataRow("saved = v")]
		[DataRow("local t = {}; t[v] = 1")]
		[DataRow("local t = {}; t[1] = v")]
		[DataRow("local t = { v }")]
		[DataRow("local t = { [v] = 3 }")]
		[DataRow("local t = { x = v }")]
		[DataRow("local lost : object = v")]
		[DataRow("local lost : object <const> = v")]
		[DataRow("local lost : V <close> = v")]
		[DataRow("host.Saved = v")]
		[DataRow("local sink = host; sink:Echo(v, 1)")]
		[DataRow("local sink = host; sink:Echo(1, v)")]
		[DataRow("local copy : V = unknown")]
		[DataRow("local copy : V = type(1)")]
		[DataRow("local copy : V = nil")]
		[DataRow("local holder : LuaDLR.Test.NativeViewTests.Holder = host.Holder; holder.Value = v")]
		[DataRow("return cast(object, v)")]
		[DataRow("return v:GetType()")]
		[DataRow("return v:ToString()")]
		[DataRow("return v == nil")]
		[DataRow("return v == v")]
		[DataRow("return #v")]
		[DataRow("return v .. 'text'")]
		[DataRow("return host:Accept(v)")]
		[DataRow("return host:Reference(v)")]
		[DataRow("host.Slots[0] = v")]
		[DataRow("return host:Echo(v)")]
		[DataRow("return host:Generic(v)")]
		[DataRow("return v")]
		[DataRow("return 3, v, nil")]
		[DataRow("return unknown(v)")]
		[DataRow("return unknown:call(v, 1)")]
		[DataRow("local function f(x) return x end; return f(v)")]
		[DataRow("local function f(...) return ... end; return f(1, v)")]
		[DataRow("return pcall(print, v)")]
		[DataRow("return xpcall(print, tostring, v)")]
		[DataRow("local function f(x : V) return x.Value end; return f()")]
		[DataRow("local function f(x : V) return x.Value end; return f(nil)")]
		[DataRow("local function f(x : V) return x.Value end; return f(v, v)")]
		[DataRow("local function f(x : V) return x.Value end; return f(unknown())")]
		public void EscapesFailOnlyWhenExecuted(string code)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var result = env.DoChunk($$"""
				local V <const> = clr.LuaDLR.Test.NativeViewTests.View
				return function(v : V, host : LuaDLR.Test.NativeViewTests.Host, fail : bool)
					if fail then {{code}} end
					return v.Value
				end
				""", "escape.lua");
			var callback = (Delegate)result[0];
			var run = callback.Method.CreateDelegate<Func<View, Host, bool, LuaResult>>(callback.Target);
			int row = 10;
			var host = new Host();
			Assert.AreEqual(10, run(new View(ref row), host, false)[0]);
			var e = Assert.ThrowsExactly<LuaRuntimeException>(() => run(new View(ref row), host, true));
			StringAssert.Contains(e.Message.ToLowerInvariant(), "view");
			Assert.IsNull(host.Saved);
			Assert.IsNull(host.Slots[0]);
		}

		[TestMethod]
		[DataRow("pcall(leak)")]
		[DataRow("xpcall(leak, function(e) return e end)")]
		public void ProtectedCallsNormalizeViewErrors(string call)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk($$"""
				local function leak()
					local h : LuaDLR.Test.NativeViewTests.Host = host
					return h.Current
				end
				return {{call}}
				""", "protected.lua");
			Assert.AreEqual(2, result.Count);
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains(((string)result[1]).ToLowerInvariant(), "view");
		}

		[TestMethod]
		public void TypedHostCallAcceptsAnOrdinaryDynamicArgumentAlongsideAView()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, int>>("typed", """
				local V <const> = clr.LuaDLR.Test.NativeViewTests.View
				local delta = 3
				local first : V, second : V = host.Current, host.Current
				host:Add(first, delta)
				return second.Value
				""", "host");
			Assert.AreEqual(3, run(new Host()));
		}

		public ref struct Holder
		{
			public View Value;
		}

		public struct Counter
		{
			public int Value;
		}

		[TestMethod]
		public void MixedSignaturePreservesTheMutableAlias()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<View, object, int>>("run", """
				local function update(v : LuaDLR.Test.NativeViewTests.View, c : LuaDLR.Test.NativeViewTests.Counter) : int
					c.Value = v.Value
					return c.Value
				end
				return update(view, counter)
				""", "view", "counter");
			object box = new Counter();
			int row = 10;
			Assert.AreEqual(10, run(new View(ref row), box));
			Assert.AreEqual(10, ((Counter)box).Value);
		}

		[TestMethod]
		public void ClrDelegateWithMixedSignatureReceivesAValueCopy()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<View, object, Func<View, Counter, int>, int>>("run",
				"return apply(view, counter)", "view", "counter", "apply");
			object box = new Counter();
			int row = 10;
			Assert.AreEqual(10, run(new View(ref row), box, (v, c) => c.Value = v.Value));
			Assert.AreEqual(0, ((Counter)box).Value);
		}

		public delegate int Apply(View view);
		public sealed class Host
		{
			public int Visit(Apply apply) => apply(Current);
			public void Add(View view, int delta) => view.Value += delta;
			private int value;
			public View Current => new View(ref value);
			public Holder Holder => default;
			public void Reference(ref View value) { }
			public void Accept<T>(T value) where T : allows ref struct { }
			public object Saved;
			public object[] Slots { get; } = new object[1];
			public object Echo(object value) => value;
			public T Generic<T>(T value) => value;
		}

		private sealed class ExpressionDebugger : ILuaDebug
		{
			public LuaDebugLevel Level => LuaDebugLevel.Expression;
			public LuaChunk CreateChunk(Lua lua, LambdaExpression expr)
				=> LuaExceptionDebugger.Default.CreateChunk(lua, expr);
		}

		[TestMethod]
		[DataRow(false, "v:Increment()")]
		[DataRow(true, "v:Increment()")]
		[DataRow(true, "(v):Increment()")]
		[DataRow(true, "v:Add(1)")]
		[DataRow(true, "local copy : V = v; copy:Increment(); v = copy")]
		[DataRow(true, "local n = v.Next")]
		[DataRow(true, "local n = v[1]")]
		public void ByValueCallbackProtectsOwnStateAndPreservesLinkedEdits(bool debug, string operation)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["source"] = host;
			var chunk = lua.CompileChunk($$"""
				local host : LuaDLR.Test.NativeViewTests.Host = source
				local V <const> = clr.LuaDLR.Test.NativeViewTests.View
				local delta = 2
				return host:Visit(function(v : V) : int
					v.Value = v.Value + delta;
					{{operation}}
					return v.Local
				end)
				""", "visit.lua", debug ? new LuaCompileOptions { DebugEngine = new ExpressionDebugger() } : null);
			if (operation.StartsWith("local n = "))
			{
				// Non-readonly getters operate on a defensive copy.
				var result = env.DoChunk(chunk);
				Assert.AreEqual(1, result.Count);
				Assert.AreEqual(0, result[0]);
			}
			else
				StringAssert.Contains(Assert.ThrowsExactly<LuaRuntimeException>(() => env.DoChunk(chunk)).Message, "immutable");
			Assert.AreEqual(2, host.Current.Value);
		}

		[TestMethod]
		public void LocalFunctionPassesALinkedCopyToTypedCalls()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<View, Host, Apply, int>>("run", """
				local V <const> = clr.LuaDLR.Test.NativeViewTests.View
				local function update(v : V) : int
					local copy : V = v
					host:Add(copy, 2)
					return apply(copy)
				end
				return update(view)
				""", "view", "host", "apply");

			int row = 10;
			Assert.AreEqual(13, run(new View(ref row), new Host(), v => ++v.Value));
			Assert.AreEqual(13, row);
		}

		[TestMethod]
		public void StoredFunctionReceivesAFreshViewAndCapturesOnlyOrdinaryState()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var result = env.DoChunk("""
				local delta : int = 2
				local function update(v : LuaDLR.Test.NativeViewTests.View)
					v.Value = v.Value + delta
					delta = delta + 1
					local x = v.Value
					return function() return x end
				end
				return update
				""", "update.lua");
			Assert.AreEqual(1, result.Count);
			var update = (Delegate)result[0];
			Assert.AreEqual(Expression.GetDelegateType(typeof(View), typeof(LuaResult)), update.GetType());
			var invoke = update.Method.CreateDelegate<Func<View, LuaResult>>(update.Target);

			int first = 5, second = 10;
			var read = (Func<LuaResult>)invoke(new View(ref first))[0];
			invoke(new View(ref second));
			Assert.AreEqual(7, first);
			Assert.AreEqual(13, second);
			first = -1;
			Assert.AreEqual(7, read()[0]);
		}
	}
}
