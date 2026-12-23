using System;
using System.Reflection;

namespace Neo.IronLua
{
	internal static class LuaClose
	{
		private static readonly MethodInfo dispose = typeof(IDisposable).GetMethod(nameof(IDisposable.Dispose));

		private static object GetCloser(LuaTable table)
			=> table.MetaTable?.GetMemberValue("__close", rawGet: true);

		// Lua values keep their Lua semantics even if their CLR implementation is disposable.
		private static IDisposable GetDisposable(object value)
			=> value is IDisposable resource && LuaGlobal.LuaTypeTest(value) == "userdata" ? resource : null;

		public static void Validate(object value, string name)
		{
			if (value is null or false or LuaFile)
				return;
			if (value is LuaTable table && GetCloser(table) != null)
				return;
			if (GetDisposable(value) is IDisposable resource)
			{
				LuaEmit.CheckReceiver(resource, dispose, false);
				return;
			}
			throw new LuaRuntimeException($"variable '{name}' got a non-closable value", 1, true);
		}

		public static void Close(object value, Exception error)
		{
			if (LuaThread.DeferClose(value, error))
				return;
			if (value is LuaTable table)
			{
				// Lua checks presence at declaration, then looks up the current handler at exit.
				var reason = error == null ? null : LuaErrorScope.UnwindValue(error);
				table.InvokeDirect(GetCloser(table), new[] { table, reason });
			}
			else if (value is LuaFile file)
				file.close();
			else
				GetDisposable(value)?.Dispose();
		}
	}
}
