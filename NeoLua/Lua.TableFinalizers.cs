using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Neo.IronLua
{
	public partial class Lua
	{
		private TableFinalizers tableFinalizers;
		private ConditionalWeakTable<LuaTable, object> weakValues;

		internal void TrackWeakValues(LuaTable table)
			=> LazyInitializer.EnsureInitialized(ref weakValues).AddOrUpdate(table, null);

		internal TableFinalizer RegisterFinalizer(LuaTable table)
			=> LazyInitializer.EnsureInitialized(ref tableFinalizers).Register(table);

		internal bool RunningFinalizers => tableFinalizers?.Running == true;

		internal void RunPendingFinalizers() => tableFinalizers?.Drain();

		internal void CollectTables()
		{
			GC.Collect();
			// A dead value can strand its strong key in a table that is never
			// read again. Release it before the next explicit collection.
			if (weakValues != null)
				foreach (var pair in weakValues)
					pair.Key.SweepWeak();
			if (tableFinalizers?.HasRegistrations == true)
			{
				GC.WaitForPendingFinalizers();
				tableFinalizers.Drain();
			}
		}

		// Only marked tables own a finalizable object. Until the CLR discovers
		// garbage the engine holds just a weak handle, even for cyclic tables.
		internal sealed class TableFinalizer
		{
			private readonly TableFinalizers owner;
			internal readonly LuaTable Table;
			internal readonly Slot Entry;

			internal sealed class Slot
			{
				internal readonly WeakReference<TableFinalizer> Live;
				internal Slot(TableFinalizer target) => Live = new(target, trackResurrection: true);
				internal TableFinalizer Pending;
			}

			internal TableFinalizer(TableFinalizers owner, LuaTable table)
			{
				this.owner = owner;
				Table = table;
				Entry = new Slot(this);
			}

			// Never enter the Lua runtime on the CLR finalizer thread.
			~TableFinalizer() => owner.Enqueue(this);
		}

		internal sealed class TableFinalizers
		{
			private readonly LinkedList<TableFinalizer.Slot> registrations = new();
			private volatile bool pending;
			private bool closed, closeRequested;
			internal bool Running { get; private set; }

			internal bool HasRegistrations
			{
				get { lock (registrations) return registrations.Count != 0; }
			}

			internal TableFinalizer Register(LuaTable table)
			{
				lock (registrations)
				{
					if (closed)
						return null;
					var receiver = new TableFinalizer(this, table);
					registrations.AddFirst(receiver.Entry);
					return receiver;
				}
			}

			internal void Enqueue(TableFinalizer receiver)
			{
				lock (registrations)
				{
					if (closed)
						return;
					receiver.Entry.Pending = receiver;
					pending = true;
				}
			}

			internal void Drain(bool close = false)
			{
				if (!close && !pending)
					return;

				// Lua orders by registration, independently of CLR finalizer order.
				// Detach a batch before invoking user code, which can register again.
				List<TableFinalizer> batch = new();
				lock (registrations)
				{
					if (closed)
						return;
					if (Running)
					{
						closeRequested |= close;
						return;
					}
					Running = true;
					closed = close;
					pending = false;
					for (var node = registrations.First; node != null;)
					{
						var current = node;
						node = node.Next;
						var receiver = current.Value.Pending;
						if (receiver == null && !close)
							continue;
						registrations.Remove(current);
						if (receiver == null && !current.Value.Live.TryGetTarget(out receiver))
							continue;
						GC.SuppressFinalize(receiver);
						batch.Add(receiver);
					}
				}

				try
				{
					foreach (var receiver in batch)
					{
						try
						{
							receiver.Table.RunFinalizer();
						}
						catch (Exception)
						{
							// A failing __gc cannot abort collection or skip later hooks.
						}
					}
				}
				finally
				{
					bool finish;
					lock (registrations)
					{
						Running = false;
						finish = closeRequested;
						closeRequested = false;
					}
					if (finish)
						Drain(close: true);
				}
			}
		}
	}
}
