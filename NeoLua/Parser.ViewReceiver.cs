using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Neo.IronLua
{
	internal static partial class Parser
	{
		// A mutable ref struct can retain a by-value argument in one of its
		// fields. Validate the selected accessor or overload, including calls
		// nested inside argument-conversion and module-access guards.
		private sealed class ViewReceiver : DynamicExpressionVisitor
		{
			private readonly Scope scope;
			private readonly Token token;
			private readonly Expression receiver;

			public ViewReceiver(Scope scope, Token token, Expression receiver)
			{
				this.scope = scope;
				this.token = token;
				this.receiver = receiver;
			}

			private void Check(Expression value, ParameterInfo parameter = null)
			{
				if (value.Type.IsByRefLike && parameter?.IsDefined(typeof(ScopedRefAttribute), false) != true
					&& !scope.CanStoreView(receiver, value))
					throw ParseError(token, "Cannot pass a scoped view to a receiver that may outlive it.");
			}

			private void CheckCall(MethodInfo method, IReadOnlyList<Expression> arguments)
			{
				if (LuaEmit.IsReadOnly(receiver.Type, method))
					return;
				var parameters = method.GetParameters();
				for (int i = 0; i < arguments.Count; i++)
					Check(arguments[i], parameters[i]);
			}

			protected override Expression VisitMethodCall(MethodCallExpression node)
			{
				if (node.Object != receiver)
					return base.VisitMethodCall(node);
				CheckCall(node.Method, node.Arguments);
				return node;
			}

			protected override Expression VisitIndex(IndexExpression node)
			{
				if (node.Object != receiver)
					return base.VisitIndex(node);
				CheckCall(node.Indexer.GetMethod, node.Arguments);
				return node;
			}

			protected override Expression VisitBinary(BinaryExpression node)
			{
				if (node.NodeType == ExpressionType.Assign)
				{
					if (node.Left is IndexExpression index && index.Object == receiver)
					{
						CheckCall(index.Indexer.SetMethod, index.Arguments);
						Check(node.Right);
						return node;
					}
					if (node.Left is MemberExpression member && member.Expression == receiver)
					{
						Check(node.Right);
						return node;
					}
				}
				return base.VisitBinary(node);
			}
		}
	}
}
