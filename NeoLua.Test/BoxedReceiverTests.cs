using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class BoxedReceiverTests
	{
		public struct Restricted
		{
			public readonly int ReadOnly;
			public const int Literal = 6;
			public int Value;
			public int PrivateSet { get => Value; private set => Value = value; }
			public int PrivateGet { private get => ++Value; set => Value = value; }
			public int InitOnly { get => Value; init => Value = value; }
			public int this[int index] { get => Value; private set => Value = value; }
			public int this[string key] { private get => ++Value; set => Value = value; }
			public int this[bool flag] { get => Value; init => Value = value; }
		}

		[TestMethod]
		[DataRow("box.PrivateSet = 7", "PrivateSet")]
		[DataRow("local n = box.PrivateGet", "PrivateGet")]
		[DataRow("box.InitOnly = 7", "InitOnly")]
		[DataRow("box:set_InitOnly(7)", "InitOnly")]
		[DataRow("local set = box.set_InitOnly; set(box, 7)", "InitOnly")]
		[DataRow("local set = boundSetter.Delegate; set(7)", "InitOnly")]
		[DataRow("local set = boundSetter:CreateDelegate(actionType); set(7)", "InitOnly")]
		[DataRow("call(boundSetter)", "InitOnly")]
		[DataRow("box.ReadOnly = 7", "ReadOnly")]
		[DataRow("T.Literal = 7", "Literal")]
		[DataRow("box[1] = 7", "Item")]
		[DataRow("local n = box['key']", "Item")]
		[DataRow("box[true] = 7", "Item")]
		[DataRow("box:set_Item(true, 7)", "Item")]
		[DataRow("local set = box.set_Item; set(box, true, 7)", "Item")]
		public void InaccessibleOperationsReportTheMemberAndLeaveStorageUnchanged(string operation, string member)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var initial = new Restricted { Value = 6 };
			object box = initial;
			env["box"] = box;
			env["T"] = LuaType.GetType(typeof(Restricted));
			env["boundSetter"] = new LuaMethod(box, typeof(Restricted).GetProperty(nameof(Restricted.InitOnly)).SetMethod);
			env["actionType"] = typeof(System.Action<int>);
			env["call"] = new System.Action<System.Action<int>>(a => a(7));

			var result = env.DoChunk($"return pcall(function() {operation} end)", "restricted.lua");

			Assert.AreEqual(6, ((Restricted)box).Value);
			Assert.AreEqual(0, ((Restricted)box).ReadOnly);
			Assert.AreEqual(false, result[0]);
			Assert.IsInstanceOfType<string>(result[1]);
			StringAssert.Contains((string)result[1], member);
		}

		[TestMethod]
		public void PublicAccessorsStayAvailable()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			object box = new Restricted { Value = 6 };
			env["box"] = box;

			var result = env.DoChunk("""
				box.PrivateGet = 7
				local n = box[1]
				box['key'] = 8
				return n, box.PrivateSet
				""", "restricted.lua");

			Assert.AreEqual(7, result[0]);
			Assert.AreEqual(8, result[1]);
			Assert.AreEqual(8, ((Restricted)box).Value);
		}

		public struct Counter
		{
			public int Value;
			public int Property
			{
				get => ++Value;
				set => Value = value;
			}
			public int this[int delta]
			{
				get => Value += delta;
				set => Value = value + delta;
			}

			public void Increment() => Value++;
			public void Add(int delta) => Value += delta;
			public void Add(int a, int b) => Value += a + b;
		}

		[TestMethod]
		[DataRow("alias.Value = 7")]
		[DataRow("alias.Property = 7")]
		[DataRow("alias[2] = 5")]
		[DataRow("alias:Increment()")]
		[DataRow("local increment = alias.Increment; increment(alias)")]
		[DataRow("local add = alias.Add; add(alias, 1)")]
		[DataRow("local n = alias.Property")]
		[DataRow("local n = alias[1]")]
		public void MutationsUseTheHostBox(string operation)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			object box = new Counter { Value = 6 };
			env["counter"] = box;

			var result = env.DoChunk($"local alias = counter; {operation}; return alias, counter.Value", "box.lua");

			Assert.AreSame(box, result[0]);
			Assert.AreEqual(7, ((Counter)box).Value);
			Assert.AreEqual(7, result[1]);
		}
	}
}
