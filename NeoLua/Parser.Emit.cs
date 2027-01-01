#region -- copyright --
//
// Licensed to the Apache Software Foundation (ASF) under one
// or more contributor license agreements.  See the NOTICE file
// distributed with this work for additional information
// regarding copyright ownership.  The ASF licenses this file
// to you under the Apache License, Version 2.0 (the
// "License"); you may not use this file except in compliance
// with the License.  You may obtain a copy of the License at
// 
//   http://www.apache.org/licenses/LICENSE-2.0
// 
// Unless required by applicable law or agreed to in writing,
// software distributed under the License is distributed on an
// "AS IS" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF ANY
// KIND, either express or implied.  See the License for the
// specific language governing permissions and limitations
// under the License.
//
#endregion
using System;
using System.Dynamic;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace Neo.IronLua
{
	#region -- enum ReflectionFlag ------------------------------------------------------

	///////////////////////////////////////////////////////////////////////////////
	/// <summary></summary>
	[Flags]
	internal enum ReflectionFlag
	{
		None = 0,
		Static = 1,
		Instance = 2,
		NonPublic = 4,
		Public = 8,
		IgnoreCase = 16,
		NoException = 32,
		NoArguments = 64
	} //enum ReflectionFlag

	#endregion

	#region -- class Parser -------------------------------------------------------------

	///////////////////////////////////////////////////////////////////////////////
	/// <summary></summary>
	internal static partial class Parser
	{
		private static readonly Func<Expression, Expression> getExpressionFunction = GetExpression;
		private static readonly Func<Expression, Type> getExpressionTypeFunction = GetExpressionType;

		#region -- Debug-Information ------------------------------------------------------

		private static Expression WrapDebugInfo(bool lWrap, bool lAfter, Token tStart, Token tEnd, Expression expr)
		{
			if (lWrap)
			{
				if (lAfter)
				{
					if (expr.Type == typeof(void))
						return Expression.Block(expr, GetDebugInfo(tStart, tEnd));
					else
					{
						ParameterExpression r = Expression.Variable(expr.Type);
						return Expression.Block(r.Type, new ParameterExpression[] { r },
							Expression.Assign(r, expr),
							GetDebugInfo(tStart, tEnd),
							r);
					}
				}
				else
					return Expression.Block(GetDebugInfo(tStart, tEnd), expr);
			}
			else
				return expr;
		} // func WrapDebugInfo

		private static Expression GetDebugInfo(Token tStart, Token tEnd)
		{
			return Expression.DebugInfo(tStart.Start.Document, tStart.Start.Line, tStart.Start.Col, tEnd.End.Line, tEnd.End.Col);
		} // func GetDebugInfo

		#endregion

		#region -- Emit Helper ------------------------------------------------------------

		private static Expression SafeExpression(Func<Expression> f, Token tokenStart)
		{
			try
			{
				return f();
			}
			catch (LuaEmitException e)
			{
				throw ParseError(tokenStart, e.Message);
			}
		} // func SafeExpression

		private static Expression ConvertExpressionNoneEmit(Lua runtime, Token tokenStart, Expression expr, Type toType, bool forceType)
		{
			expr = LuaEmit.ConvertToSingleResultExpression(expr, null, toType, runtime.GetConvertBinder);

			if (forceType) // force
				return Lua.EnsureType(expr, typeof(object));
			else
				return expr;
		} // func ConvertExpressionNoneEmit

		private static Expression ConvertObjectExpression(Lua runtime, Token tokenStart, Expression expr, bool convertToObject = false)
		{
			return ConvertExpressionNoneEmit(runtime, tokenStart, expr, typeof(object), convertToObject);
		} // func ConvertObjectExpression

		private static Expression ConvertExpression(Lua runtime, Token tokenStart, Expression expr, Type toType)
		{
			// dynamic convert
			if (LuaEmit.TryConvert(expr, expr.Type, toType, runtime.GetConvertBinder, out var result))
				return (Expression)result;
			else
				throw ParseError(tokenStart, ((LuaEmitException)result).Message);
		} // func ConvertExpression

		private static Expression ConvertExpression(Scope scope, Token tokenStart, Expression expr, Type toType)
		{
			if (toType == typeof(object) || toType == typeof(LuaResult) || expr.Type == toType)
				return ConvertExpression(scope.Runtime, tokenStart, expr, toType);
			return ConvertMemberExpression(scope, tokenStart, expr, toType);
		}

		private static Expression ConvertMemberExpression(Scope scope, Token tokenStart, Expression expr, Type toType)
			=> SafeExpression(() => scope.BindMember(module =>
				LuaEmit.ConvertWithRuntime(scope.Runtime, expr, expr.Type, toType, module)), tokenStart);

		private static Expression GetResultExpression(Lua runtime, Token tStart, Expression expr, int index)
			=> SafeExpression(() => LuaEmit.GetResultExpression(expr, index), tStart);

		private static Expression UnaryOperationExpression(Scope scope, Token tStart, ExpressionType op, Expression expr)
		{
			var runtime = scope.Runtime;
			if (op != ExpressionType.ArrayLength)
				expr = ConvertObjectExpression(runtime, tStart, expr);
			var views = new TemporaryViews();
			expr = views.Track(expr);
			var dynamicOperand = LuaEmit.IsDynamicType(expr.Type);
			var length = op == ExpressionType.ArrayLength;
			var module = length && !expr.Type.IsArray || dynamicOperand && op != ExpressionType.Not ? scope.Module : null;
			Expression Emit(LuaMemberAccess access) => LuaEmit.UnaryOperationExpression(runtime, op, expr, expr.Type, true, module, access);
			var simple = length || op == ExpressionType.Not || dynamicOperand || LuaEmit.IsLuaNumber(expr.Type);
			return views.Guard(SafeExpression(() => simple ? Emit(null) : scope.BindMember(Emit), tStart));
		} // func UnaryOperationExpression

		private static Expression BinaryOperationExpression(Scope scope, Token tStart, ExpressionType op, Expression expr1, Expression expr2)
		{
			var runtime = scope.Runtime;
			var views = new TemporaryViews();
			expr1 = views.Track(ConvertObjectExpression(runtime, tStart, expr1));
			expr2 = views.Track(ConvertObjectExpression(runtime, tStart, expr2));
			var condition = op is ExpressionType.AndAlso or ExpressionType.OrElse;
			var dynamicOperand = LuaEmit.IsDynamicType(expr1.Type) || LuaEmit.IsDynamicType(expr2.Type);
			var module = !condition && dynamicOperand ? scope.Module : null;
			Expression Emit(LuaMemberAccess access) => LuaEmit.BinaryOperationExpression(runtime, op, expr1, expr1.Type, expr2, expr2.Type, true, module, access);
			var simple = condition || dynamicOperand || LuaEmit.IsLuaNumber(expr1.Type) && LuaEmit.IsLuaNumber(expr2.Type);
			return views.Guard(SafeExpression(() => simple ? Emit(null) : scope.BindMember(Emit), tStart));
		} // func BinaryOperationExpression

		private static Expression ConcatOperationExpression(Lua runtime, Token tStart, Expression[] args)
		{
			if (Array.Exists(args, c => LuaEmit.IsDynamicType(c.Type))) // we have a dynamic type in the list -> to the concat on runtime
			{
				return SafeExpression(() => Expression.Call(Lua.ConcatStringMethodInfo, Expression.NewArrayInit(typeof(object),
					from e in args select ConvertObjectExpression(runtime, tStart, e, true))), tStart);
			}
			else
			{
				Expression AsString(Expression e)
					=> LuaEmit.IsLuaNumber(e.Type)
						? Expression.Call(typeof(LuaTable), nameof(LuaTable.ConcatString), null, Expression.Convert(e, typeof(object)))
						: ConvertExpression(runtime, tStart, e, typeof(string));

				return SafeExpression(() => args.Length == 2
					? Expression.Call(typeof(LuaString), nameof(LuaString.Concat), null, AsString(args[0]), AsString(args[1]))
					: Expression.Call(typeof(LuaString), nameof(LuaString.Concat), null,
						Expression.NewArrayInit(typeof(string), args.Select(AsString))), tStart);
			}
		} // func ConcatOperationExpression

		private static Expression MemberGetSandbox(Scope scope, Expression getMember, Expression instance, string sMember)
		{
			return scope.Options.SandboxCore(getMember, instance, sMember);
		} // func MemberGetSandbox

		// Reads and writes may themselves call __index or __newindex.
		private static DynamicExpression ModuleDynamic(Scope scope, Token token, CallSiteBinder binder, params Expression[] args)
			=> DynamicCall(scope, token, binder, args);

		private static Expression MemberGetExpressionCore(Scope scope, Token tokenStart, Expression instance, string memberName, LuaMemberRead readMode)
		{
			var lua = scope.Runtime;
			var targetType = instance.Type;
			if (LuaEmit.IsDynamicType(targetType))
			{
				// Like SetCall, bind a static view producer before the DLR would
				// box it. Probe metadata only, then bind with the caller's grants.
				if (readMode == LuaMemberRead.Callable || scope.Options.GetType() != typeof(LuaCompileOptions)
					|| scope.Options.DynamicSandbox != null || ResolveTypeReference(instance) is not LuaType owner
					|| !LuaMemberAccess.CanAccess(owner.Type, LuaMemberAccess.All)
					|| !owner.EnumerateMembers<MethodInfo>(LuaMethodEnumerate.Static, memberName, false, LuaMemberAccess.All)
						.Any(m => m.ReturnType.IsByRefLike && !m.ContainsGenericParameters && LuaEmit.IsPropertyMethod(m)))
					return ModuleDynamic(scope, tokenStart, lua.GetGetMemberBinder(memberName, readMode), ConvertObjectExpression(lua, tokenStart, instance, true));

				targetType = owner.Type;
				instance = null;
			}

			return SafeExpression(() => scope.BindMember(module =>
			{
				Expression result;
				switch (LuaEmit.TryGetMember(instance, targetType, memberName, false, out result, module, readMode, lua))
				{
					case LuaTryGetMemberReturn.None:
						throw new LuaEmitException(LuaEmitException.MemberNotFound, targetType.Name, memberName);
					case LuaTryGetMemberReturn.NotReadable:
						throw new LuaEmitException(LuaEmitException.CanNotReadMember, targetType.Name, memberName);
					case LuaTryGetMemberReturn.ValidExpression:
						if (instance == null)
							return result;
						if (result.Type.IsByRef && instance.Type.IsValueType)
							throw ParseError(tokenStart, LuaEmitException.GetMessageText(LuaEmitException.ManagedReference, memberName));
						if (result.Type.IsByRef || !instance.Type.IsValueType && result is MemberExpression { Member: FieldInfo { IsInitOnly: false } }
							&& LuaStruct.IsStruct(result.Type))
						{
							var read = ModuleDynamic(scope, tokenStart, lua.GetGetMemberBinder(memberName, readMode), instance);
							if (LuaStruct.IsStruct(result.Type.GetElementType() ?? result.Type))
								scope.Root.KnownBorrows.Add(read);
							return read;
						}
						return result;
					default:
						throw new ArgumentException("Internal return type of TryGetMember");
				}
			}), tokenStart);
		} // func MemberGetExpressionCore

		private static Expression MemberGetExpression(Scope scope, Token tokenStart, Expression instance, string memberName, LuaMemberRead readMode = LuaMemberRead.Callable)
			=> MemberGetSandbox(scope, MemberGetExpressionCore(scope, tokenStart, instance, memberName, readMode), instance, memberName);

		private static bool MayExport(Expression value)
			=> value.Type.IsByRefLike || value.Type == typeof(object) || value.Type == typeof(LuaResult)
				|| value.Type == typeof(LuaVarArg) || value.Type.IsValueType && typeof(IBoxable).IsAssignableFrom(value.Type);

		private static Expression TableOperand(Scope scope, Token token, Expression isTable, Expression input, Expression ordinary)
		{
			// Assignments already stage computed operands. A typed producer can
			// still reach this point directly, including as the last rawset argument.
			// Emit its whole expression only once, after the key has been evaluated.
			if (input.Type.IsByRefLike && input is not ParameterExpression)
			{
				var temp = Expression.Variable(input.Type);
				return Expression.Block(new[] { temp }, Expression.Assign(temp, input),
					Expression.Condition(isTable, ExportObject(scope, token, temp, BoxTarget.TableOperand), Lua.EnsureType(temp, typeof(object))));
			}
			return Expression.Condition(isTable, ExportObject(scope, token, input, BoxTarget.TableOperand), ordinary);
		}

		private static Expression DynamicSet(Scope scope, Token token, CallSiteBinder binder, Expression[] operands, Expression value)
		{
			// A single site may alternate between CLR receivers and Lua tables.
			// Capture the receiver once, before the key and the right-hand side.
			if (operands[0] == scope.Root.Environment || !MayExport(value))
				return ModuleDynamic(scope, token, binder, operands);
			// A member store on a local has no intervening key evaluation.
			// Test the local directly without introducing another live borrow.
			if (operands.Length == 2 && operands[0] is ParameterExpression)
			{
				operands[^1] = TableOperand(scope, token, Expression.TypeIs(operands[0], typeof(LuaTable)), value, operands[^1]);
				return ModuleDynamic(scope, token, binder, operands);
			}
			var receiver = Expression.Variable(operands[0].Type);
			var read = Expression.Assign(receiver, operands[0]);
			operands[0] = receiver;
			operands[^1] = TableOperand(scope, token, Expression.TypeIs(receiver, typeof(LuaTable)), value, operands[^1]);
			return Expression.Block(new[] { receiver }, read, ModuleDynamic(scope, token, binder, operands));
		}

		private static Expression MemberSetExpressionCore(Scope scope, Token tokenStart, Expression instance, string memberName, Expression set)
		{
			var lua = scope.Runtime;
			if (LuaEmit.IsDynamicType(instance.Type) || !instance.Type.IsValueType &&
				(instance.Type.GetRuntimeProperties().Any(p => p.Name == memberName &&
					(p.PropertyType.IsByRef || LuaStruct.IsStruct(p.PropertyType) && LuaEmit.IsDynamicType(set.Type)))
				|| instance.Type.GetRuntimeFields().Any(f => f.Name == memberName && LuaStruct.IsStruct(f.FieldType))))
			{
				return DynamicSet(scope, tokenStart, lua.GetSetMemberBinder(memberName), new[]
				{
					ConvertObjectExpression(lua, tokenStart, instance, true),
					ConvertObjectExpression(lua, tokenStart, set, true)
				}, set);
			}

			return SafeExpression(() => scope.BindMember(module =>
			{
				Expression result;
				switch (LuaEmit.TrySetMember(instance, instance.Type, memberName, false, setType => LuaEmit.ConvertWithRuntime(lua, set, set.Type, setType, module), out result, module))
				{
					case LuaTrySetMemberReturn.None:
						throw new LuaEmitException(LuaEmitException.MemberNotFound, instance.Type.Name, memberName);
					case LuaTrySetMemberReturn.NotWritable:
						if (instance.Type.IsByRefLike)
							return Expression.Block(instance, set, Lua.ThrowExpression($"Member '{memberName}' is not writable on a scoped view."));
						if (LuaStruct.IsStruct(instance.Type) || instance.Type.GetRuntimeProperties().Any(p =>
							p.Name == memberName && LuaStruct.IsStruct(p.PropertyType) && LuaMemberAccess.CanAccess(p, module)))
							return Expression.Block(instance, set, Lua.ThrowExpression(
								LuaEmitException.GetMessageText(LuaEmitException.CanNotWriteMember, instance.Type.Name, memberName)));
						throw new LuaEmitException(LuaEmitException.CanNotWriteMember, instance.Type.Name, memberName);
					case LuaTrySetMemberReturn.ValidExpression:
						return result;
					default:
						throw new ArgumentException("Internal return type of TrySetMember");
				}
			}), tokenStart);
		} // func MemberSetExpressionCore

		private static Expression MemberSetExpression(Scope scope, Token tokenStart, Expression instance, string memberName, bool setMethodMember, Expression set)
		{
			var runtime = scope.Runtime;
			if (instance == scope.Root.Environment)
				scope.Root.Imports?.Write(memberName);
			// Assign the value to a member
			if (setMethodMember)
			{
				return Expression.Call(
					 ConvertExpression(runtime, tokenStart, instance, typeof(LuaTable)),
					 Lua.TableDefineMethodLightMethodInfo,
					 Expression.Constant(memberName, typeof(string)),
					 ConvertExpression(runtime, tokenStart, set, typeof(Delegate))
				);
			}
			else
				return MemberSetExpressionCore(scope, tokenStart, instance, memberName, set);
		} // func MemberSetExpression

		private static Expression IndexGetExpression(Scope scope, Token tStart, Expression instance, Expression[] indexes, bool singleResult)
		{
			if (instance.Type == typeof(LuaTable))
			{
				if (indexes.Length == 1)
				{
					var arg = indexes[0];

					if (LuaTable.IsIndexKey(arg.Type)) // integer access
					{
						return MemberGetSandbox(
							scope,
							Expression.Call(instance, Lua.TableGetValueKeyIntMethodInfo,
								ConvertExpression(scope.Runtime, tStart, arg, typeof(int)),
								Expression.Constant(false)
							),
							instance, null
						);
					}
					else if (arg.Type == typeof(string)) // member access
					{
						return MemberGetSandbox(
							scope,
							Expression.Call(instance, Lua.TableGetValueKeyStringMethodInfo,
								arg,
								Expression.Constant(false),
								Expression.Constant(false)
							),
							instance, null
						);
					}
					else // key access
					{
						return MemberGetSandbox(
							scope,
							Expression.Call(instance, Lua.TableGetValueKeyObjectMethodInfo,
								ConvertObjectExpression(scope.Runtime, tStart, arg, true),
								Expression.Constant(false)
							),
							instance, null
						);
					}
				}
				else
				{
					return MemberGetSandbox(
						scope,
						Expression.Call(instance, Lua.TableGetValueKeyListMethodInfo,
							Expression.NewArrayInit(typeof(object), from i in indexes select ConvertObjectExpression(scope.Runtime, tStart, i, true)),
							Expression.Constant(false)
						),
						instance, null
					);
				}
			}
			else if ((instance.Type == typeof(LuaResult) || instance.Type == typeof(LuaVarArg)) && indexes.Length == 1)
			{
				return MemberGetSandbox(
					scope,
					Expression.MakeIndex(
						Expression.Convert(instance, typeof(ILuaValues)),
						Lua.ValuesIndexPropertyInfo,
						new Expression[] { ConvertExpression(scope.Runtime, tStart, indexes[0], typeof(int)) }
					),
					instance, null
				);
			}
			else if (LuaEmit.IsDynamicType(instance.Type) || instance.Type.IsArray && LuaStruct.IsStruct(instance.Type.GetElementType())
				|| !instance.Type.IsValueType && instance.Type.GetRuntimeProperties().Any(p => p.PropertyType.IsByRef && p.GetIndexParameters().Length != 0))
				return MemberGetSandbox(scope, DynamicCall(scope, tStart, scope.Runtime.GetGetIndexMember(new CallInfo(indexes.Length), singleResult),
					LuaEmit.CreateDynamicArgs(instance, instance.Type, indexes, getExpressionFunction, getExpressionTypeFunction)), instance, null);
			else
				return MemberGetSandbox(scope, SafeExpression(() => scope.BindMember(module =>
					LuaEmit.GetIndex(scope.Runtime, instance, indexes, getExpressionFunction, getExpressionTypeFunction, true, module)), tStart), instance, null);
		} // func IndexGetExpression

		private static Expression IndexSetExpression(Scope scope, Token tStart, Expression instance, Expression[] indexes, Expression set)
		{
			var runtime = scope.Runtime;
			if (instance == scope.Root.Environment && indexes.Length == 1 && indexes[0] is ConstantExpression { Value: string name })
				scope.Root.Imports?.Write(name);
			if (instance.Type == typeof(LuaTable))
			{
				if (MayExport(set))
					set = ExportObject(scope, tStart, set, BoxTarget.TableValue);
				if (indexes.Length == 1)
				{
					var arg = indexes[0];
					if (LuaTable.IsIndexKey(arg.Type)) // integer access
					{
						return Expression.Call(instance, Lua.TableSetValueKeyIntMethodInfo,
							 ConvertExpression(runtime, tStart, arg, typeof(int)),
							 ConvertObjectExpression(runtime, tStart, set, true),
							 Expression.Constant(false)
						 );
					}
					else if (arg.Type == typeof(string)) // member access
					{
						return Expression.Call(instance, Lua.TableSetValueKeyStringMethodInfo,
							 arg,
							 ConvertObjectExpression(runtime, tStart, set, true),
							 Expression.Constant(false),
							 Expression.Constant(false)
						 );
					}
					else // key access
					{
						return Expression.Call(instance, Lua.TableSetValueKeyObjectMethodInfo,
							 ConvertObjectExpression(runtime, tStart, arg, true),
							 ConvertObjectExpression(runtime, tStart, set, true),
							 Expression.Constant(false)
						 );
					}
				}
				else
				{
					return Expression.Call(instance, Lua.TableSetValueKeyListMethodInfo,
						Expression.NewArrayInit(typeof(object), from i in indexes select ConvertObjectExpression(runtime, tStart, i, true)),
						ConvertObjectExpression(runtime, tStart, set, true),
						Expression.Constant(false)
					);
				}
			}
			else if (LuaEmit.IsDynamicType(instance.Type) || instance.Type.IsArray && LuaStruct.IsStruct(instance.Type.GetElementType())
				|| !instance.Type.IsValueType && instance.Type.GetRuntimeProperties().Any(p => p.GetIndexParameters().Length != 0 &&
					(p.PropertyType.IsByRef || LuaStruct.IsStruct(p.PropertyType) && LuaEmit.IsDynamicType(set.Type))))
				return DynamicSet(scope, tStart, runtime.GetSetIndexMember(new CallInfo(indexes.Length)),
					LuaEmit.CreateDynamicArgs(instance, instance.Type, indexes, set, getExpressionFunction, getExpressionTypeFunction), set);
			else
				return SafeExpression(() => scope.BindMember(module =>
					LuaEmit.SetIndex(runtime, instance, indexes, set, getExpressionFunction, getExpressionTypeFunction, true, module)), tStart);
		} // func IndexSetExpression

		private static Expression DynamicCallArgument(Scope scope, Token start, ArgumentsList arguments, Expression argument, int index, bool forceObject)
		{
			// Neither integers nor references can expand. Preserve their static types.
			if (argument.Type == typeof(LuaInteger) || argument.Type == typeof(LuaReference))
				return argument;
			// Only an unannotated final positional argument can expand.
			if (index == arguments.Count - 1 && arguments.CallInfo.ArgumentNames.Count == 0 && arguments.Annotations?[index] == null)
				return Lua.EnsureType(argument, typeof(object));
			if (argument.Type == typeof(LuaVarArg))
				return GetResultExpression(scope.Runtime, start, argument, 0);
			return ConvertObjectExpression(scope.Runtime, start, argument, forceObject);
		}

		// The module is the final DLR operand. Record the caller after evaluating
		// the receiver and arguments, which can themselves make calls on other lines.
		private static DynamicExpression DynamicCall(Scope scope, Token token, CallSiteBinder binder, IEnumerable<Expression> args, int?[] aliases = null, Type[] annotations = null)
		{
			if (!scope.Options.TrackSourceLocations)
				return LuaModuleBinder.Dynamic(scope.Module, binder, args, aliases, annotations);
			var module = scope.Module ?? Expression.Constant(null, typeof(Assembly));
			return LuaModuleBinder.Dynamic(Expression.Block(scope.RecordCall(token), module), binder, args, aliases, annotations);
		}

		private static Expression InvokeExpression(Scope scope, Token tStart, Expression instance, InvokeResult result, ArgumentsList arguments, bool lParse)
		{
			var invoke = typeof(Delegate).IsAssignableFrom(instance.Type) ? instance.Type.GetMethod("Invoke") : null;
			var hasStructSignature = LuaStruct.HasStructSignature(instance.Type);
			if (arguments.Annotations != null && (arguments.Expressions.Any(arg => arg.Type.IsByRefLike)
				|| instance is ConstantExpression { Value: LuaType { Type: { IsByRefLike: true } } }))
				throw ParseError(tStart, "Cannot combine scoped views with argument annotations.");
			ConstantExpression constInstance = instance as ConstantExpression;
			LuaType t;
			if (!arguments.RequiresDynamicBinding && constInstance is not null && (t = constInstance.Value as LuaType) is not null && t.Type is not null
				&& (t.Type.IsByRefLike || !arguments.Expressions.Any(c => LuaEmit.IsDynamicType(c.Type)))) // known argument types
			{
				return SafeExpression(() => scope.BindMember(module =>
					LuaEmit.NewObject(scope.Runtime, t.Type, arguments.CallInfo, arguments.Expressions,
						getExpressionFunction, getExpressionTypeFunction, true, module)), tStart);
			}
			else if (arguments.RequiresDynamicBinding || LuaEmit.IsDynamicType(instance.Type) || constInstance?.Value is LuaType
				|| (invoke != null && LuaEmit.NeedsOutputDispatch(invoke, arguments.Expressions))
				|| (hasStructSignature && !invoke.GetParameters().Any(p => p.ParameterType.IsByRefLike)))
			{
				var args = arguments.Expressions;
				var operands = new Expression[args.Length + 1];
				operands[0] = ConvertExpression(scope.Runtime, tStart, instance, typeof(object));
				for (var i = 0; i < args.Length; i++)
					operands[i + 1] = DynamicCallArgument(scope, tStart, arguments, args[i], i, true);
				// A statically typed view cannot be passed to the DLR. Only the
				// original table writers may consume its object representation.
				if (args.Length is 2 or 3 && args[^1].Type.IsByRefLike && !arguments.RequiresDynamicBinding
					&& arguments.CallInfo.ArgumentNames.Count == 0)
				{
					var callable = Expression.Variable(operands[0].Type);
					var table = Expression.Variable(operands[1].Type);
					var read = Expression.Assign(callable, operands[0]);
					var target = Expression.Assign(table, operands[1]);
					var writer = Expression.Variable(typeof(Delegate));
					var check = Expression.Assign(writer, Expression.Condition(Expression.TypeIs(table, typeof(LuaTable)),
						Expression.Call(typeof(LuaGlobal), nameof(LuaGlobal.TableWriter), null, callable, Expression.Constant(args.Length)),
						Expression.Default(typeof(Delegate))));
					var store = Expression.ReferenceNotEqual(writer, Expression.Default(typeof(Delegate)));
					operands[0] = Expression.Condition(store, Expression.Convert(writer, typeof(object)), callable);
					operands[1] = table;
					operands[^1] = TableOperand(scope, tStart, store, args[^1], operands[^1]);
					return Expression.Block(new[] { callable, table, writer }, read, target, check, EnsureInvokeResult(scope, tStart,
						DynamicCall(scope, tStart, scope.Runtime.GetInvokeBinder(arguments.CallInfo), operands), result, instance, null));
				}
				return EnsureInvokeResult(scope, tStart,
					DynamicCall(scope, tStart, scope.Runtime.GetInvokeBinder(arguments.CallInfo), operands, arguments.Aliases, arguments.Annotations),
					result, instance, null);
			}
			else if (invoke != null)
			{
				// The guard and the call must see the same delegate, even for
				// expressions such as a property with a side-effecting getter.
				var target = Expression.Variable(instance.Type, "#delegate");
				Expression Invoke(Expression callable, MethodInfo signature, Expression[] args)
				{
					if (!scope.Options.TrackSourceLocations)
						return Expression.Invoke(callable, args);
					var location = scope.RecordCall(tStart);
					if (args.Length == 0 || args[^1].Type.IsByRefLike || signature.GetParameters()[^1].ParameterType.IsByRef)
						return Expression.Block(location, Expression.Invoke(callable, args));

					// Keep by-reference operands addressable. An ordinary final
					// argument can be evaluated once before updating the caller.
					var last = Expression.Variable(args[^1].Type);
					args[^1] = Expression.Block(new[] { last }, Expression.Assign(last, args[^1]), location, last);
					return Expression.Invoke(callable, args);
				}

				Expression Bind(Expression callable, MethodInfo invoke)
					=> SafeExpression(() => scope.BindMember(module => LuaEmit.BindParameter<Expression>(
						scope.Runtime,
						args => Invoke(callable, invoke, args),
						invoke.GetParameters(),
						arguments.CallInfo,
						arguments.Expressions,
						getExpressionFunction, getExpressionTypeFunction, true, callable, module)), tStart);

				var call = Bind(target, invoke);
				if (hasStructSignature)
				{
					// A mixed signature cannot use the dynamic binder: its view must
					// stay typed even when ordinary Lua struct aliases use the body.
					Type BodyType(Type type) => LuaStruct.IsStruct(type) ? typeof(object) : type;
					var signature = invoke.GetParameters().Select(p => BodyType(p.ParameterType)).Append(BodyType(invoke.ReturnType));
					var bodyType = Expression.GetDelegateType(signature.ToArray());
					var body = Expression.Variable(bodyType, "#body");
					var lookup = Expression.Call(typeof(LuaStruct), nameof(LuaStruct.Body), null, target);
					var luaCall = Bind(body, bodyType.GetMethod("Invoke"));
					call = Expression.Block(new[] { body }, Expression.Assign(body, Expression.TypeAs(lookup, bodyType)),
						Expression.Condition(Expression.NotEqual(body, Expression.Constant(null, bodyType)),
							luaCall, Lua.EnsureType(call, luaCall.Type)));
				}
				return EnsureInvokeResult(scope, tStart,
					Expression.Block(new[] { target }, Expression.Assign(target, instance), call),
					result, instance, null);
			}
			else
				throw ParseError(tStart, LuaEmitException.GetMessageText(LuaEmitException.InvokeNoDelegate, instance.Type.Name));
		}  // func InvokeExpression

		private static ParameterExpression ArgumentLocal(Expression value)
		{
			value = DebugArgument(value) ?? value;
			if (value is BlockExpression before && before.Expressions.Count == 2 && before.Expressions[0] is DebugInfoExpression)
				value = before.Result;
			return value as ParameterExpression;
		}

		private static Expression InvokeMemberExpression(Scope scope, Token tStart, Expression instance, string memberName, bool colonCall, InvokeResult result, ArgumentsList arguments)
		{
			// A declared struct local is stored as object to preserve writable aliases.
			// Use its declared type for overload selection but pass the original box
			// to the same conversions as the dynamic binder.
			Type ArgumentType(Expression value)
				=> ArgumentLocal(value) is { } local && scope.GetStructType(local) is Type declared
					&& Nullable.GetUnderlyingType(declared) == null ? declared : value.Type;

			var args = arguments.Expressions;
			if (arguments.RequiresDynamicBinding && (instance.Type.IsByRefLike || args.Any(c => c.Type.IsByRefLike)))
				throw ParseError(tStart, "Cannot combine scoped views with ref arguments or argument annotations.");
			// A typed receiver can bind the view parameter directly, even when
			// another argument (such as a captured number) needs conversion.
			var dynamicArgs = arguments.RequiresDynamicBinding || !instance.Type.IsByRefLike && !args.Any(c => c.Type.IsByRefLike)
				&& (args.Any(c => LuaEmit.IsDynamicType(ArgumentType(c))) || LuaEmit.NeedsIntegerDispatch(scope.Runtime, instance, memberName, args)
					|| LuaEmit.NeedsInterfaceDispatch(instance.Type, memberName));
			if (!colonCall && instance is ConstantExpression { Value: LuaType luaType })
			{
				if (dynamicArgs)
					return InvokeExpression(scope, tStart, MemberGetExpression(scope, tStart, instance, memberName), result, arguments, true);
				return EnsureInvokeResult(scope, tStart,
					SafeExpression(() => scope.BindMember(module =>
					{
						if (!LuaEmit.TryInvokeMember(scope.Runtime, luaType, null, arguments.CallInfo, args, memberName, false, GetExpression, ArgumentType, true, out Expression expr, module))
							throw new LuaEmitException(LuaEmitException.MemberNotFound, instance.Type, memberName);
						return expr;
					}), tStart), result, null, memberName
				);
			}
			else if (LuaEmit.IsDynamicType(instance.Type) || dynamicArgs || !instance.Type.IsValueType &&
				instance.Type.GetRuntimeMethods().Any(m => m.Name == memberName && m.ReturnType.IsByRef))
			{
				var dynamicArguments = new Expression[arguments.Count + 1];

				// first argument is the instance
				dynamicArguments[0] = ConvertObjectExpression(scope.Runtime, tStart, instance, false);

				for (var i = 0; i < args.Length; i++)
					dynamicArguments[i + 1] = DynamicCallArgument(scope, tStart, arguments, args[i], i, args[i].Type.IsByRefLike);

				return DynamicMemberCall(scope, tStart, memberName, arguments, dynamicArguments, result, instance);
			}
			else
			{
				return EnsureInvokeResult(scope, tStart,
					SafeExpression(() => scope.BindMember(module =>
					{
						if (!LuaEmit.TryInvokeMember(scope.Runtime, LuaType.GetType(instance.Type), instance, arguments.CallInfo, args, memberName, false, GetExpression, ArgumentType, true, out Expression expr, module))
							throw new LuaEmitException(LuaEmitException.MemberNotFound, instance.Type, memberName);
						return expr;
					}), tStart), result, instance, memberName
				);
			}
		} // func InvokeMemberExpression
		
		private static Expression DynamicMemberCall(Scope scope, Token token, string name, ArgumentsList arguments, Expression[] args, InvokeResult result, Expression instance)
		{
			// Result conversion recognizes the dynamic call node, not an enclosing block.
			Expression Finish(Expression call) => EnsureInvokeResult(scope, token, call, result, instance, name);

			var callInfo = arguments.CallInfo;
			var memberBinder = scope.Runtime.GetInvokeMemberBinder(name, callInfo);
			var type = args[0].Type;
			if (type != typeof(object) && !type.IsInterface && !typeof(LuaTable).IsAssignableFrom(type))
				return Finish(DynamicCall(scope, token, memberBinder, args, arguments.Aliases, arguments.Annotations));

			// A table call t:f(x) reads t.f before evaluating x and calls it with t as self.
			// Store each expression once so nested calls do not duplicate their argument trees.
			var values = args.Select(a => Expression.Variable(a.Type)).ToArray();
			var receiver = values[0];
			var isTable = Expression.TypeIs(receiver, typeof(LuaTable));
			var method = Expression.Variable(typeof(object), "method");
			var body = new Expression[args.Length + 2];
			body[0] = Expression.Assign(receiver, args[0]);
			body[1] = Expression.IfThen(isTable, Expression.Assign(method,
				MemberGetExpression(scope, token, Lua.EnsureType(receiver, typeof(object)), name)));
			for (var i = 1; i < args.Length; i++)
				body[i + 1] = Expression.Assign(values[i], args[i]);

			var tableCall = new CallInfo(callInfo.ArgumentCount + 1, callInfo.ArgumentNames);
			body[^1] = Expression.Condition(isTable,
				Finish(DynamicCall(scope, token, scope.Runtime.GetInvokeBinder(tableCall), values.Prepend(method), arguments.Aliases, arguments.Annotations)),
				Finish(DynamicCall(scope, token, memberBinder, values, arguments.Aliases, arguments.Annotations)));
			return Expression.Block(values.Append(method), body);
		}

		private static Expression EnsureInvokeResult(Scope scope, Token tStart, Expression expr, InvokeResult result, Expression instance, string memberName)
		{
			switch (result)
			{
				case InvokeResult.LuaResult:
					if (expr.Type == typeof(void))
						return Lua.EnsureType(MemberGetSandbox(scope, expr, instance, memberName), typeof(LuaResult), forResult: true);
					if (expr.Type == typeof(object))
						return ConvertExpression(scope.Runtime, tStart, expr, typeof(LuaResult));
					else
						return MemberGetSandbox(scope, expr, instance, memberName);
				case InvokeResult.Object:
					if (LuaEmit.IsDynamicType(expr.Type))
						return MemberGetSandbox(scope, DynamicExpression.Dynamic(scope.Runtime.GetConvertBinder(typeof(object)), typeof(object), ConvertExpression(scope.Runtime, tStart, expr, typeof(object))), instance, memberName);
					else
						return MemberGetSandbox(scope, expr, instance, memberName);
				default:
					return MemberGetSandbox(scope, expr, instance, memberName);
			}
		} // func EnsureInvokeResult

		#endregion

		internal static Type GetDelegateType(MethodInfo mi, bool hasTarget = false)
		{
			var parameters = mi.GetParameters().Select(p => p.ParameterType);
			if (!mi.IsStatic && !hasTarget)
			{
				var receiver = mi.DeclaringType;
				parameters = parameters.Prepend(receiver.IsValueType ? receiver.MakeByRefType() : receiver);
			}
			else if (mi.IsStatic && hasTarget)
				parameters = parameters.Skip(1);
			return Expression.GetDelegateType(parameters.Append(mi.ReturnType).ToArray());
		} // func GetDelegateType

		internal static Delegate CreateDelegate(object firstArgument, MethodInfo mi, Type delegateType = null)
		{
			if (LuaEmit.IsInitOnlySetter(mi))
				throw new LuaRuntimeException(LuaEmit.InitOnlyError(mi), null);

			if ((mi.CallingConvention & CallingConventions.VarArgs) != 0)
				throw new ArgumentException("Call of VarArgs not implemented.");

			if (firstArgument == null)
			{
				delegateType ??= GetDelegateType(mi);
				if (mi.IsStatic || !mi.DeclaringType.IsInterface)
					return mi.CreateDelegate(delegateType);

				// CreateDelegate cannot open a constructed generic interface method.
				// Emit the call directly and check each interface receiver, since the
				// same delegate can receive both writable boxes and snapshots.
				var signature = delegateType.GetMethod("Invoke").GetParameters();
				if (signature.Length == 0 || signature[0].ParameterType.IsValueType
					|| !mi.DeclaringType.IsAssignableFrom(signature[0].ParameterType))
					throw new ArgumentException($"The first delegate parameter must be a '{mi.DeclaringType.Name}' receiver.");
				var args = signature.Select(p => Expression.Parameter(p.ParameterType, p.Name)).ToArray();
				Expression call = Expression.Call(args[0], mi, args.Skip(1));
				if (args[0].Type.IsInterface)
				{
					var check = Expression.Call(typeof(LuaEmit), nameof(LuaEmit.CheckReceiver), null,
						args[0], Expression.Constant(mi, typeof(MemberInfo)), Expression.Constant(false));
					call = Expression.Block(check, call);
				}
				return Expression.Lambda(delegateType, call, args).Compile();
			}

			if (!mi.IsStatic)
				LuaEmit.CheckReceiver(firstArgument, mi, false);
			return mi.CreateDelegate(delegateType ?? GetDelegateType(mi, true), firstArgument);
		} // func CreateDelegateFromMethodInfo

		private static Type GetExpressionType(Expression e)
			=> e.Type;

		private static Expression GetExpression(Expression e)
			=> e;
	} // class Parser

	#endregion
}
