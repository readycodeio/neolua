using System;

namespace Neo.IronLua
{
	/// <summary>Provides explicit object representations of a value or view.</summary>
	/// <remarks>
	/// Implementations are responsible for the lifetime of the returned objects and their targets.
	/// Neither method promises an independent copy. Callers must request the required access
	/// directly and must not fall back to the other method.
	/// </remarks>
	public interface IBoxable
	{
		/// <summary>Provides read-only access to the target.</summary>
		/// <returns>A non-null read-only representation.</returns>
		/// <exception cref="NotSupportedException">The provider cannot supply read-only access.</exception>
		object Box();

		/// <summary>Provides writable access to the target.</summary>
		/// <returns>A non-null representation whose writes affect the intended target.</returns>
		/// <exception cref="NotSupportedException">The provider cannot supply writable access.</exception>
		object BoxMutable();
	}
}
