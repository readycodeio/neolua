using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class BoxedReceiverTests
	{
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
		[DataRow("local increment = alias.Increment; increment()")]
		[DataRow("local add = alias.Add; add(1)")]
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
