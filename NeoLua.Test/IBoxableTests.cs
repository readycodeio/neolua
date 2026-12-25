using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Linq.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class IBoxableTests
	{
		[TestMethod]
		public void MutableContractExtendsTheSingleMethodBaseContract()
		{
			var contract = typeof(Lua).Assembly.GetType("Neo.IronLua.IBoxable");
			Assert.IsNotNull(contract, "NeoLua must expose Neo.IronLua.IBoxable.");
			Assert.IsTrue(contract.IsPublic && contract.IsInterface);

			var mutable = typeof(Lua).Assembly.GetType("Neo.IronLua.IBoxableMutable");
			Assert.IsNotNull(mutable);
			Assert.IsTrue(mutable.IsPublic && mutable.IsInterface && contract.IsAssignableFrom(mutable));
			Assert.AreEqual("Box", contract.GetMethods().Single().Name);
			Assert.AreEqual("BoxMutable", mutable.GetMethods().Single().Name);
			foreach (var method in contract.GetMethods().Concat(mutable.GetMethods()))
			{
				Assert.IsTrue(method.IsAbstract && !method.IsStatic && !method.IsGenericMethod);
				Assert.AreEqual(0, method.GetParameters().Length);
				Assert.AreEqual(typeof(object), method.ReturnType);
			}
		}

		private struct Buffer(int[] data) : IBoxableMutable
		{
			public readonly object Box() => Array.AsReadOnly(data);
			public readonly object BoxMutable() => data;
		}

		[TestMethod]
		public void OrdinaryStructSuppliesReadOnlyAndWritableAccessToTheSameBuffer()
		{
			var data = new[] { 1 };
			var buffer = new Buffer(data);
			var readOnly = (ReadOnlyCollection<int>)buffer.Box();
			var writable = (int[])buffer.BoxMutable();
			Assert.AreSame(data, writable);
			writable[0] = 7;
			Assert.AreEqual(7, readOnly[0]);
		}

		public readonly ref struct View(object handle) : IBoxable
		{
			public object Box() => handle;
			public object BoxMutable() => throw new NotSupportedException("The view is read-only.");
		}

		private delegate object BoxView(View view);

		[TestMethod]
		public void LuaCallsBoxOnATypedReadOnlyView()
		{
			using var lua = new Lua();
			var box = lua.CreateLambda<BoxView>("box", "return view:Box()");
			var handle = new object();
			Assert.AreSame(handle, box(new View(handle)));
		}

		[TestMethod]
		public void LuaPropagatesAnUnsupportedConversionOnATypedView()
		{
			using var lua = new Lua();
			var boxMutable = lua.CreateLambda<BoxView>("boxMutable", "return view:BoxMutable()");
			Assert.ThrowsExactly<NotSupportedException>(() => boxMutable(new View(new object())));
		}

		private ref struct BufferView(ReadOnlyCollection<int> readOnly, int[] writable) : IBoxableMutable
		{
			object IBoxable.Box() => readOnly;
			object IBoxableMutable.BoxMutable() => writable;
		}

		private delegate object BoxBuffer(BufferView view);

		private ref struct MutableView : IBoxableMutable
		{
			public int Calls;
			object IBoxable.Box() => ++Calls;
			object IBoxableMutable.BoxMutable() => ++Calls;
		}

		private delegate LuaResult ExportViews(ref readonly MutableView read, ref MutableView write);

		[TestMethod]
		public void ExplicitObjectConversionProtectsReadonlyStorageButUsesTheWritableAddress()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<ExportViews>("views", """
				local first : object = read
				local second : object = write
				return first, second
				""");
			var read = new MutableView { Calls = 2 };
			var write = new MutableView { Calls = 5 };
			CollectionAssert.AreEqual(new object[] { 3, 6 }, run(in read, ref write).Values);
			Assert.AreEqual(2, read.Calls);
			Assert.AreEqual(6, write.Calls);
		}

		[TestMethod]
		public void TypedCallsReachExplicitImplementationsWithoutBoxingTheView()
		{
			var view = Expression.Parameter(typeof(BufferView));
			BoxBuffer Compile(Type contract)
			{
				var map = typeof(BufferView).GetInterfaceMap(contract);
				var call = Expression.Call(view, map.TargetMethods.Single());
				return Expression.Lambda<BoxBuffer>(call, view).Compile();
			}

			var box = Compile(typeof(IBoxable));
			var boxMutable = Compile(typeof(IBoxableMutable));
			var writable = new[] { 1 };
			var readOnly = Array.AsReadOnly(writable);
			var buffer = new BufferView(readOnly, writable);
			Assert.AreSame(readOnly, box(buffer));
			Assert.AreSame(writable, boxMutable(buffer));
		}
	}
}
