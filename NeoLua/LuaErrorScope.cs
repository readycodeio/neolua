using System;

namespace Neo.IronLua
{
	// Handlers run synchronously. Each managed coroutine has its own thread,
	// and child tasks must not capture the exception via ExecutionContext.
	internal readonly struct LuaErrorScope : IDisposable
	{
		[ThreadStatic]
		private static Exception current;
		private readonly Exception previous;

		internal LuaErrorScope(Exception error)
		{
			previous = current;
			current = error;
		}

		internal static Exception Current => current;

		public void Dispose() => current = previous;
	}
}
