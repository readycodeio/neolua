using System;

namespace Neo.IronLua
{
	/// <summary>Provides explicit object representations of a value or view.</summary>
	/// <remarks>
	/// Implementations are responsible for the lifetime of the returned objects and their targets.
	/// A representation need not be an independent copy. A provider can implement
	/// <see cref="IBoxableMutable"/> for a separate hook on writable references.
	/// </remarks>
	public interface IBoxable
	{
		/// <summary>Returns the provider's non-null object representation.</summary>
		object Box();
	}

	/// <summary>Supplies a distinct representation for writable references.</summary>
	/// <remarks>A failed call to this hook is never retried with <see cref="IBoxable.Box"/>.</remarks>
	public interface IBoxableMutable : IBoxable
	{
		/// <summary>Returns the provider's non-null representation for a writable reference.</summary>
		/// <exception cref="NotSupportedException">The provider cannot supply writable access.</exception>
		object BoxMutable();
	}
}
