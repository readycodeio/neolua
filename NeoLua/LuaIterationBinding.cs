using System;
using System.Linq.Expressions;

namespace Neo.IronLua
{
	/// <summary>A guarded, statically typed enumerable for a dynamic loop source.</summary>
	public sealed class LuaIterationBinding
	{
		/// <summary>Rows may be evaluated only when the guard holds for this source.</summary>
		public LuaIterationBinding(Expression matches, Expression rows, Func<Expression, Expression> wrap = null)
			=> (Matches, Rows, Wrap) = (matches, rows, wrap);

		/// <summary>Runtime type and identity checks, evaluated once per loop.</summary>
		public Expression Matches { get; }
		/// <summary>Enumerable with a statically visible cursor type.</summary>
		public Expression Rows { get; }
		/// <summary>Optional host representation for a view exported through IBoxable.</summary>
		public Func<Expression, Expression> Wrap { get; }
	}
}
