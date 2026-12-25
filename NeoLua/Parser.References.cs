using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

namespace Neo.IronLua
{
	internal static partial class Parser
	{
		private static Expression ParseReferenceArgument(Scope scope, ILuaLexer code)
		{
			code.Next(); // contextual ref
			var start = code.Current;
			var value = ParseExpression(scope, code, InvokeResult.Object, scope.EmitExpressionDebug, argument: true);
			if (value.Type.IsByRefLike)
				throw ParseError(start, "Cannot pass a scoped view by reference.");
			if (value is ParameterExpression local)
			{
				if (scope.IsConstLocal(local))
					throw ParseError(start, $"Cannot pass const variable '{local.Name}' by reference.");
				return scope.AddressOf(local);
			}

			// A temporary can supply an existing writable box. It cannot be rebound.
			return NewReference(ConvertObjectExpression(scope.Runtime, start, value), typeof(object), false);
		}

		private static NewExpression NewReference(Expression value, Type declaredType, bool assignable)
			=> Expression.New(typeof(LuaReference).GetConstructor(new[] { typeof(object), typeof(Type), typeof(bool) }),
				Lua.EnsureType(value, typeof(object)), Expression.Constant(declaredType, typeof(Type)), Expression.Constant(assignable));

		// Once the whole chunk is parsed we know which bindings need addressable
		// storage. This includes reads and closures emitted before the first ref.
		private sealed class ReferenceLocals : DynamicExpressionVisitor
		{
			private readonly GlobalScope root;
			private readonly Dictionary<ParameterExpression, (ParameterExpression Slot, Type DeclaredType)> locals = new();

			public ReferenceLocals(GlobalScope root)
				=> this.root = root;

			// A repeated local has shared storage even when the ordinary input
			// precedes its explicit ref. Match lexical bindings, never values.
			public int?[] FindAliases(List<Expression> arguments)
			{
				int?[] aliases = null;
				for (var i = 0; i < arguments.Count; i++)
				{
					if (arguments[i] is not ParameterExpression local || !locals.TryGetValue(local, out var entry))
						continue;
					var index = arguments.IndexOf(entry.Slot);
					if (index >= 0)
						(aliases ??= new int?[arguments.Count])[i] = index;
				}
				return aliases;
			}

			public IEnumerable<ParameterExpression> Addressed => locals.Keys;

			public ParameterExpression LocalOf(ParameterExpression reference)
				=> reference.Type == typeof(LuaReference)
					? locals.FirstOrDefault(pair => pair.Value.Slot == reference).Key : null;

			public ParameterExpression Address(ParameterExpression local, Type declaredType)
			{
				if (!locals.TryGetValue(local, out var entry))
				{
					entry = (Expression.Variable(typeof(LuaReference), local.Name), declaredType);
					locals.Add(local, entry);
				}
				return entry.Slot;
			}

			protected override Expression VisitParameter(ParameterExpression node)
				=> locals.TryGetValue(node, out var entry)
					? Lua.EnsureType(Expression.Property(entry.Slot, nameof(LuaReference.Value)), node.Type)
					: node;

			protected override Expression VisitBinary(BinaryExpression node)
			{
				if (node.NodeType != ExpressionType.Assign || node.Left is not ParameterExpression local || !locals.TryGetValue(local, out var entry))
					return base.VisitBinary(node);

				var value = Expression.Property(entry.Slot, nameof(LuaReference.Value));
				Expression write = Expression.Assign(value, Lua.EnsureType(Visit(node.Right), typeof(object)));
				if (root.AssignmentInputs != null && root.AssignmentInputs.TryGetValue(node, out var input))
				{
					// Under a borrow the slot checks the original Lua value, before
					// normal conversion can truncate a fraction or turn nil into zero.
					// Only the selected branch evaluates the assignment's right side.
					var raw = LuaEmit.ConvertWithRuntime(root.Runtime, input, input.Type, typeof(object));
					var pinned = Expression.Block(Expression.Assign(value, Visit(raw)), value);
					write = Expression.Condition(Expression.Property(entry.Slot, nameof(LuaReference.IsPinned)), pinned, write);
				}
				return Lua.EnsureType(write, node.Type);
			}

			protected override Expression VisitBlock(BlockExpression node)
			{
				var body = Visit(node.Expressions);
				if (!node.Variables.Any(locals.ContainsKey))
					return node.Update(node.Variables, body);

				var initializers = new List<Expression>();
				var variables = node.Variables.ToArray();
				for (int i = 0; i < variables.Length; i++)
				{
					if (!locals.TryGetValue(variables[i], out var entry))
						continue;
					initializers.Add(Expression.Assign(entry.Slot, NewReference(Expression.Default(variables[i].Type), entry.DeclaredType, true)));
					variables[i] = entry.Slot;
				}
				return node.Update(variables, initializers.Concat(body));
			}

			// Keep the incoming CLR signature and create the cell once per invocation.
			private Expression VisitBody(IEnumerable<ParameterExpression> parameters, Expression body)
			{
				var visited = Visit(body);
				var captured = parameters.Where(locals.ContainsKey).ToArray();
				if (captured.Length == 0)
					return visited;
				return Expression.Block(captured.Select(p => locals[p].Slot),
					captured.Select(p => (Expression)Expression.Assign(locals[p].Slot, NewReference(p, locals[p].DeclaredType, true))).Append(visited));
			}

			protected override Expression VisitLambda<T>(Expression<T> node)
				=> node.Update(VisitBody(node.Parameters, node.Body), node.Parameters);

			// The compiler-generated filter runs before the catch body owns a slot.
			protected override CatchBlock VisitCatchBlock(CatchBlock node)
				=> node.Variable != null && locals.ContainsKey(node.Variable)
					? node.Update(node.Variable, node.Filter, VisitBody(new[] { node.Variable }, node.Body))
					: base.VisitCatchBlock(node);
		}
	}
}
