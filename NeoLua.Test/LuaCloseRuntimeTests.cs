using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaCloseRuntimeTests
	{
		[TestMethod]
		public void CloserReceivesTheOriginalTableAndError()
		{
			var value = new LuaTable { MetaTable = new LuaTable() };
			var reason = new LuaTable();
			object seen = null;
			value.MetaTable["__close"] = new Action<object, object>((self, error) =>
			{
				Assert.AreSame(value, self);
				seen = error;
			});
			LuaClose.Validate(value, "a");
			Assert.IsNull(seen);
			LuaClose.Close(value, new LuaRuntimeException(reason, 0));
			Assert.AreSame(reason, seen);
			LuaClose.Close(value, new LuaRuntimeException(null, 0));
			Assert.IsNull(seen);
			LuaClose.Close(value, new InvalidOperationException("host"));
			Assert.AreEqual("host", seen);
			LuaClose.Close(value, null);
			Assert.IsNull(seen);
		}

		[TestMethod]
		public void OnlyRawMetamethodsCountAndTheCurrentOneRuns()
		{
			var mt = new LuaTable { MetaTable = new LuaTable() };
			mt.MetaTable["__index"] = new LuaTable { ["__close"] = new Action(Assert.Fail) };
			var value = new LuaTable { MetaTable = mt };
			Assert.ThrowsExactly<LuaRuntimeException>(() => LuaClose.Validate(value, "a"));

			// A non-nil entry passes the declaration check. Callability matters only on exit.
			mt["__close"] = false;
			LuaClose.Validate(value, "a");
			Assert.ThrowsExactly<LuaRuntimeException>(() => LuaClose.Close(value, null));
			var failure = new LuaRuntimeException("replacement", null);
			mt["__close"] = new Action<object, object>((_, _) => throw failure);
			Assert.AreSame(failure, Assert.ThrowsExactly<LuaRuntimeException>(() => LuaClose.Close(value, null)));
		}

		[TestMethod]
		public void OnlyNilAndFalseAreIgnored()
		{
			LuaClose.Validate(null, "a");
			LuaClose.Close(null, null);
			LuaClose.Validate(false, "a");
			LuaClose.Close(false, null);
			using var thread = new LuaThread(new Action(() => { }));
			foreach (var invalid in new object[] { true, 0, "", new LuaTable(), thread, new object() })
			{
				var failure = Assert.ThrowsExactly<LuaRuntimeException>(() => LuaClose.Validate(invalid, "resource"));
				Assert.AreEqual("variable 'resource' got a non-closable value", failure.Message);
			}
		}

		private sealed class File : LuaFile
		{
			public File() : base(new StringReader(""), null) { }
			public int Calls;
			public override LuaResult close()
			{
				Calls++;
				return base.close();
			}
		}

		[TestMethod]
		public void LuaFilesUseTheirVirtualClose()
		{
			var file = new File();
			LuaClose.Validate(file, "file");
			Assert.IsFalse(file.IsClosed);
			LuaClose.Close(file, null);
			Assert.AreEqual(1, file.Calls);
			Assert.IsTrue(file.IsClosed);
		}

		[TestMethod]
		public void ClosingTemporaryFilesReleasesOnlyTheSelectedFile()
		{
			var io = new LuaFilePackage();
			var first = io.tmpfile();
			var second = io.tmpfile();
			Assert.AreEqual("file", io.type(first));
			LuaClose.Validate(first, "file");
			LuaClose.Close(first, null);
			Assert.AreEqual("closed file", io.type(first));
			Assert.AreEqual("file", io.type(second));
			second.close();
			LuaClose.Close(second, null);
			Assert.AreEqual("closed file", io.type(second));
			var next = io.tmpfile();
			Assert.AreEqual("file", io.type(next));
			next.close();
		}

		[TestMethod]
		public void FileTypeDistinguishesClosedFilesFromOtherValues()
		{
			var io = new LuaFilePackage();
			var file = new File();
			file.close();
			Assert.AreEqual("closed file", io.type(file));
			Assert.IsNull(io.type(false));
		}

		private sealed class Resource : IDisposable
		{
			public int Calls;
			public void Dispose() => Calls++;
		}

		private struct Counter : IDisposable
		{
			public int Calls;
			void IDisposable.Dispose() => Calls++;
		}

		private struct Handle : IDisposable
		{
			public Resource Resource;
			public readonly void Dispose() => Resource.Dispose();
		}

		[TestMethod]
		public void ClassAndReadonlyDisposeAreAllowed()
		{
			var resource = new Resource();
			var handle = LuaStruct.Box(new Handle { Resource = resource });
			LuaClose.Validate(resource, "resource");
			LuaClose.Validate(handle, "handle");
			Assert.AreEqual(0, resource.Calls);
			LuaClose.Close(resource, null);
			Assert.AreEqual(1, resource.Calls);
			LuaClose.Close(handle, null);
			Assert.AreEqual(2, resource.Calls);
		}

		[TestMethod]
		public void MutatingDisposeRequiresAWritableReceiverAtDeclaration()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var snapshot = LuaStruct.Box(new Counter());
			env["snapshot"] = snapshot;
			var error = Assert.ThrowsExactly<LuaRuntimeException>(() => LuaClose.Validate(snapshot, "a"));
			StringAssert.Contains(error.Message, "Dispose");
			StringAssert.Contains(error.Message, "immutable");
			var clone = env.DoChunk("return clone(snapshot)", "close.lua")[0];
			LuaClose.Validate(clone, "a");
			LuaClose.Close(clone, null);
			Assert.AreEqual(1, ((Counter)clone).Calls);
			Assert.AreEqual(0, ((Counter)snapshot).Calls);
		}
	}
}
