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
using System.Collections.Generic;
using System.Diagnostics;
using System.Dynamic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Neo.IronLua
{
	// A Lua argument list collects even a single CLR array as one value.
	[AttributeUsage(AttributeTargets.Parameter)]
	internal sealed class LuaArgumentListAttribute : Attribute { }

	#region -- enum LuaTryGetMemberReturn ---------------------------------------------

	internal enum LuaMemberRead
	{
		Callable,    // name() or name : function(...)
		Value,       // name
		SingleValue, // name used in a single-value context
		Indexed,     // name[...]
		IndexedCall  // name[...]() or name[...] : function(...)
	}

	internal enum LuaTryGetMemberReturn
	{
		None,
		ValidExpression,
		NotReadable
	} // enum LuaTryGetMemberReturn

	#endregion

	#region -- enum LuaTrySetMemberReturn ---------------------------------------------

	internal enum LuaTrySetMemberReturn
	{
		None,
		ValidExpression,
		NotWritable
	} // enum LuaTrySetMemberReturn

	#endregion

	#region -- class LuaEmitException -------------------------------------------------

	internal class LuaEmitException : Exception
	{
		public const int ConversationNotDefined = -1;
		public const int OperatorNotDefined = -2;
		public const int InvokeNoDelegate = -3;
		public const int CanNotReadMember = -4;
		public const int CanNotWriteMember = -5;
		public const int MemberNotFound = -6;
		public const int MemberNotUnique = -7;
		public const int IndexNotFound = -8;
		public const int ManagedReference = -9;
		public const int AmbiguousCall = -10;

		private readonly int errorCode;

		public LuaEmitException(int errorCode, object arg0 = null, object arg1 = null, object arg2 = null)
			: base(GetMessageText(errorCode, arg0, arg1, arg2))
		{
			this.errorCode = errorCode;
		} // ctor

		public int Code => errorCode;

		public static string GetMessageText(int errorCode, object arg0 = null, object arg1 = null, object arg2 = null)
		{
			switch (errorCode)
			{
				case ConversationNotDefined:
					return String.Format(Properties.Resources.rsBindConversionNotDefined, arg0, arg1);
				case OperatorNotDefined:
					return String.Format(Properties.Resources.rsBindOperatorNotDefined, arg0, arg1, arg2);
				case InvokeNoDelegate:
					return String.Format(Properties.Resources.rsInvokeNoDelegate, arg0);
				case CanNotReadMember:
					return String.Format(Properties.Resources.rsMemberNotReadable, arg0, arg1);
				case CanNotWriteMember:
					return String.Format(Properties.Resources.rsMemberNotWritable, arg0, arg1);
				case MemberNotFound:
					return String.Format(Properties.Resources.rsMemberNotResolved, arg0, arg1);
				case MemberNotUnique:
					return String.Format(Properties.Resources.rsMemberNotUnique, arg0, arg1);
				case IndexNotFound:
					return String.Format(Properties.Resources.rsIndexNotFound, arg0);
				case AmbiguousCall:
					return $"Call to '{arg0}.{arg1}' is ambiguous.";
				case ManagedReference:
					return $"Cannot read '{arg0}' through a managed reference.";
				default:
					return String.Format("Code={0};Arg0={1};Arg1={2}", errorCode, arg0, arg1);
			}
		} // func GetMessageText
	} // class LuaEmitException

	#endregion

	#region -- enum LuaEmitTypeCode ---------------------------------------------------

	/// <summary>Translates type definitions to codes, that are easier to compare</summary>
	internal enum LuaEmitTypeCode
	{
		Object = 0,
		Boolean = 0x10,
		Char = 0x20,
		String = 0x30,

		SByte = 0x41,
		Byte = 0x53,
		Int16 = 0x61,
		UInt16 = 0x73,
		Int32 = 0x81,
		UInt32 = 0x93,
		Int64 = 0xA1,
		UInt64 = 0xB3,

		Single = 0xC0,
		Double = 0xD0,

		Decimal = 0xE0,
		DateTime = 0xF0,

		IntegerFlag = 0x01,
		UnsignedFlag = 0x02
	} // enum LuaEmitTypeCode

	#endregion

	#region -- interface ILuaValues ---------------------------------------------------

	/// <summary>Return values stored in a result or variable arguments.</summary>
	public interface ILuaValues
	{
		/// <summary>Access a single value.</summary>
		/// <param name="index"></param>
		/// <returns></returns>
		object this[int index] { get; }

		/// <summary>All values.</summary>
		object[] Values { get; }
		/// <summary>First value</summary>
		object Value { get; }
		/// <summary>Number of values.</summary>
		int Count { get; }
	} // interface ILuaValues

	#endregion

	#region -- class LuaEmit ----------------------------------------------------------

	internal static class LuaEmit
	{
		private const string csImplicit = "op_Implicit";
		private const string csExplicit = "op_Explicit";
		private const string csParse = "Parse";

#pragma warning disable IDE1006 // Naming Styles
		private static readonly TypeInfo DynamicMetaObjectProviderTypeInfo = typeof(IDynamicMetaObjectProvider).GetTypeInfo();
#pragma warning restore IDE1006 // Naming Styles

		#region -- Type Helper --------------------------------------------------------

		/// <summary>Should the type thread as dynamic.</summary>
		/// <param name="type"></param>
		/// <returns><c>true</c>, if the type is object or implements IDynamicMetaObjectProvider</returns>
		public static bool IsDynamicType(Type type)
			=> type == typeof(object) || DynamicMetaObjectProviderTypeInfo.IsAssignableFrom(type.GetTypeInfo());

		private static TypeInfo UnpackTypeInfo(Type type)
		{
			var ti = type.GetTypeInfo();
			if (ti.IsGenericType && ti.GetGenericTypeDefinition() == typeof(Nullable<>))
				ti = ti.GenericTypeArguments[0].GetTypeInfo();
			if (ti.IsEnum)
				ti = Enum.GetUnderlyingType(ti.AsType()).GetTypeInfo();
			return ti;
		} // func UnpackType

		/// <summary>Gets a type code for the type.</summary>
		/// <param name="type"></param>
		/// <returns></returns>
		public static LuaEmitTypeCode GetTypeCode(Type type)
			=> GetTypeCode(UnpackTypeInfo(type));

		private static LuaEmitTypeCode GetTypeCode(TypeInfo ti)
		{
			var type = ti.AsType();
			if (type == typeof(LuaInteger))
				return LuaEmitTypeCode.Int64;
			switch (type.Name[0])
			{
				case 'B':
					if (type == typeof(bool))
						return LuaEmitTypeCode.Boolean;
					else if (type == typeof(byte))
						return LuaEmitTypeCode.Byte;
					else
						return LuaEmitTypeCode.Object;
				case 'C':
					if (type == typeof(char))
						return LuaEmitTypeCode.Char;
					else
						return LuaEmitTypeCode.Object;
				case 'D':
					if (type == typeof(double))
						return LuaEmitTypeCode.Double;
					else if (type == typeof(decimal))
						return LuaEmitTypeCode.Decimal;
					else if (type == typeof(DateTime))
						return LuaEmitTypeCode.DateTime;
					else
						return LuaEmitTypeCode.Object;
				case 'I':
					if (type == typeof(int))
						return LuaEmitTypeCode.Int32;
					else if (type == typeof(short))
						return LuaEmitTypeCode.Int16;
					else if (type == typeof(long))
						return LuaEmitTypeCode.Int64;
					else
						return LuaEmitTypeCode.Object;
				case 'S':
					if (type == typeof(string))
						return LuaEmitTypeCode.String;
					else if (type == typeof(sbyte))
						return LuaEmitTypeCode.SByte;
					else if (type == typeof(float))
						return LuaEmitTypeCode.Single;
					else
						return LuaEmitTypeCode.Object;
				case 'U':
					if (type == typeof(uint))
						return LuaEmitTypeCode.UInt32;
					else if (type == typeof(ushort))
						return LuaEmitTypeCode.UInt16;
					else if (type == typeof(ulong))
						return LuaEmitTypeCode.UInt64;
					else
						return LuaEmitTypeCode.Object;
				default:
					return LuaEmitTypeCode.Object;
			}
		} // func GetTypeCode

		internal static bool TypesMatch(Type typeTo, Type typeFrom, out MemberMatchValue match, bool stringAutoConvert = true, bool toTypeIsParamsArray = false)
		{
			if (typeTo == typeFrom)
			{
				match = MemberMatchValue.Exact;
				return true;
			}

			var tiTo = UnpackTypeInfo(typeTo);
			var tiFrom = UnpackTypeInfo(typeFrom);

			if (tiTo == tiFrom)
			{
				match = MemberMatchValue.Exact;
				return true;
			}
			else if (tiTo.IsAssignableFrom(tiFrom))
			{
				var arrayDecay = !typeTo.IsArray && (typeFrom.IsArray || typeof(ILuaValues).IsAssignableFrom(typeFrom));
				match = arrayDecay ? MemberMatchValue.DynamicAutoConvert : MemberMatchValue.AssignableMatch;
				return true;
			}
			else if (toTypeIsParamsArray)
			{
				var elementTypeMatches = TypesMatch(typeTo.GetElementType(), typeFrom, out match, stringAutoConvert, toTypeIsParamsArray: false);
				return elementTypeMatches;
			}
			else if (IsDynamicType(tiFrom))
			{
				match = MemberMatchValue.DynamicAutoConvert;
				return true;
			}
			else
			{
				var tcTo = GetTypeCode(tiTo);
				var tcFrom = GetTypeCode(tiFrom);

				if (stringAutoConvert && tcTo == LuaEmitTypeCode.String && tcFrom != LuaEmitTypeCode.Object)
				{
					match = MemberMatchValue.StringAutoConvert;
					return true;
				}

				else if (tcTo is >= LuaEmitTypeCode.SByte and <= LuaEmitTypeCode.Double &&
						 (tcFrom >= LuaEmitTypeCode.SByte && tcFrom <= tcTo ||
						  tcTo == LuaEmitTypeCode.Single &&
						  tcFrom == LuaEmitTypeCode.Double)) // exception for single -> double
				{
					match = MemberMatchValue.NumericImplicitConvert;
					return true;
				}

				else if (stringAutoConvert && tcFrom == LuaEmitTypeCode.String && tcTo is >= LuaEmitTypeCode.SByte and <= LuaEmitTypeCode.Double)
				{
					match = MemberMatchValue.StringAutoConvert;
					return true;
				}

				match = MemberMatchValue.None;
				return false;
			}
		} // bool TypesMatch

		private static MemberMatchValue GetParameterMatch(ParameterInfo parameterInfo, TypeInfo argumentType, bool parameterIsParamsArray = false)
		{
			var parameterType = parameterInfo.ParameterType.GetTypeInfo();
			if (parameterType == argumentType)
				return MemberMatchValue.Exact;
			// An implicit box conversion must not tie with an exact by-value
			// match or outrank T inferred from the struct.
			else if (LuaStruct.CanHoldBox(parameterType.AsType()) && parameterType.IsAssignableFrom(argumentType) && LuaStruct.IsStruct(argumentType.AsType()))
				return MemberMatchValue.StructBox;
			else if (parameterType.ContainsGenericParameters)
				return MemberMatchValue.GenericMatch; // constraints were validated when closing this candidate
			else if (TypesMatch(parameterType.AsType(), argumentType.AsType(), out var match, toTypeIsParamsArray: parameterIsParamsArray)) // is at least assignable
			{
				return match;
			}
			else
			{
				var implicitMatch = false;
				var isExactFrom = false;
				var isExactTo = false;
				FindConvertOperator(argumentType.AsType(), parameterType.AsType(), null, ref implicitMatch, ref isExactFrom, ref isExactTo);
				return implicitMatch ? MemberMatchValue.ImplicitConversion : MemberMatchValue.None;
			}
		} // func GetParameterMatch

		private static bool IsArithmeticType(Type type)
			=> IsArithmeticType(GetTypeCode(type));

		internal static bool IsArithmeticType(LuaEmitTypeCode typeCode)
			=> IsIntegerType(typeCode) || IsFloatType(typeCode);

		public static bool IsIntegerType(LuaEmitTypeCode typeCode)
			=> (LuaEmitTypeCode.IntegerFlag & typeCode) != 0;

		private static bool IsFloatType(LuaEmitTypeCode typeCode)
		{
			switch (typeCode)
			{
				case LuaEmitTypeCode.Double:
				case LuaEmitTypeCode.Single:
					return true;
				default:
					return false;
			}
		} // func IsFloatType

		internal static bool IsLuaFunction(MethodInfo method)
			=> method is System.Reflection.Emit.DynamicMethod && method.ReturnType == typeof(LuaResult);

		private static bool IsLuaArgumentList(ParameterInfo parameter)
			=> parameter.ParameterType == typeof(object[]) &&
				(parameter.Member is MethodInfo method && IsLuaFunction(method)
				 || parameter.IsDefined(typeof(LuaArgumentListAttribute), false));

		internal static bool IsParamArray(this ParameterInfo parameterInfo)
			=> parameterInfo.ParameterType.IsArray && parameterInfo.GetCustomAttribute<ParamArrayAttribute>() is not null;

		internal static MethodInfo FindConvertOperator(Type fromType, Type toType, LuaMemberAccess module = null)
		{
			var implicitMethod = false;
			var isExactFrom = false;
			var isExactTo = false;
			return FindConvertOperator(fromType, toType, null, ref implicitMethod, ref isExactFrom, ref isExactTo, module);
		} // func FindConvertOperator

		private static MethodInfo FindConvertOperator(Type fromType, Type toType, MethodInfo currentMethodInfo, ref bool implicitMethod, ref bool isExactFrom, ref bool isExactTo, LuaMemberAccess module = null)
		{
			IEnumerable<MethodInfo> Operators(Type type)
				=> LuaType.GetType(type).EnumerateMembers<MethodInfo>(LuaMethodEnumerate.Static,
					members => members.Where(m => m.Name == csImplicit || m.Name == csExplicit), module);

			foreach (var mi in Operators(fromType).Concat(Operators(toType)))
			{
				var parameters = mi.GetParameters();

				bool testImplicit;

				// check the number of arguments
				if (parameters.Length != 1)
					continue;

				// test name
				if (mi.IsSpecialName)
				{
					if (mi.Name == csImplicit)
						testImplicit = true;
					else if (mi.Name == csExplicit)
						testImplicit = false;
					else
						continue;
				}
				else
					continue;

				// parameter ergo from
				if (!TypesMatch(parameters[0].ParameterType, fromType, out var testExactFrom))
					continue;
				// return type
				if (!TypesMatch(toType, mi.ReturnType, out var testExactTo))
					continue;

				if (currentMethodInfo == null) // no match until now, take first that fits
				{
					isExactFrom = testExactFrom == MemberMatchValue.Exact;
					isExactTo = testExactTo == MemberMatchValue.Exact;
					implicitMethod = testImplicit;
					currentMethodInfo = mi;
				}
				else if (!isExactTo && testExactTo == MemberMatchValue.Exact) // exactTo is matching -> is most important
				{
					isExactFrom = testExactFrom == MemberMatchValue.Exact;
					isExactTo = true;
					implicitMethod = testImplicit;
					currentMethodInfo = mi;
				}
				else if (testExactTo == MemberMatchValue.Exact) // check only testExactFrom
				{
					if (testExactFrom == MemberMatchValue.Exact) // nice
					{
						if (testImplicit) // perfect
						{
							isExactTo =
								isExactFrom =
								implicitMethod = true;
							currentMethodInfo = mi;
							break;
						}
						else // nearly
						{
							isExactTo =
								isExactFrom = true;
							implicitMethod = false;
							currentMethodInfo = mi;
						}
					}
					else if (!isExactFrom) // A wider numeric conversion cannot improve an exact match.
					{
						var tcCurrent = GetTypeCode(currentMethodInfo.GetParameters()[0].ParameterType);
						var tcNew = GetTypeCode(parameters[0].ParameterType);
						if (IsArithmeticType(tcCurrent) && IsArithmeticType(tcNew) && tcCurrent < tcNew)
						{
							isExactFrom = false;
							isExactTo = false;
							implicitMethod = testImplicit;
							currentMethodInfo = mi;
						}
					}
				}
				else if (isExactFrom)
				{
					var tcCurrent = GetTypeCode(currentMethodInfo.ReturnType);
					var tcNew = GetTypeCode(mi.ReturnType);
					if (IsArithmeticType(tcCurrent) && IsArithmeticType(tcNew) && tcCurrent < tcNew)
					{
						isExactFrom = testExactFrom == MemberMatchValue.Exact;
						isExactTo = false;
						implicitMethod = testImplicit;
						currentMethodInfo = mi;
					}
				}
			}
			return currentMethodInfo;
		} // func FindConvertOperator

		private static MethodInfo FindParseMethod(Type toType, LuaMemberAccess module, out bool withCultureInfo)
		{
			MethodInfo currentMethodInfo = null;
			withCultureInfo = false;

			foreach (var mi in toType.GetRuntimeMethods())
			{
				if (!mi.IsStatic || mi.Name != csParse || mi.ContainsGenericParameters || mi.IsAbstract
					|| !toType.IsAssignableFrom(mi.ReturnType) || !LuaMemberAccess.CanAccess(mi, module))
					continue;
				var parameters = mi.GetParameters();
				if (parameters.Length == 1 && parameters[0].ParameterType == typeof(string))
					currentMethodInfo = mi;
				else if (parameters.Length == 2 && parameters[0].ParameterType == typeof(string) && parameters[1].ParameterType == typeof(IFormatProvider))
				{
					withCultureInfo = true;
					return mi;
				}
			}

			return currentMethodInfo;
		} // func FindParseMethod

		private static string GetOperationMethodName(ExpressionType op)
		{
			switch (op)
			{
				case ExpressionType.Add:
					return "op_Addition";
				case ExpressionType.Subtract:
					return "op_Subtraction";
				case ExpressionType.Multiply:
					return "op_Multiply";
				case ExpressionType.Divide:
				case Lua.IntegerDivide:
					return "op_Division";
				case ExpressionType.Modulo:
					return "op_Modulus";

				case ExpressionType.Negate:
					return "op_UnaryNegation";
				case ExpressionType.OnesComplement:
					return "op_OnesComplement";

				case ExpressionType.And:
					return "op_BitwiseAnd";
				case ExpressionType.Or:
					return "op_BitwiseOr";
				case ExpressionType.ExclusiveOr:
					return "op_ExclusiveOr";

				case ExpressionType.RightShift:
					return "op_RightShift";
				case ExpressionType.LeftShift:
					return "op_LeftShift";

				case ExpressionType.GreaterThan:
					return "op_GreaterThan";
				case ExpressionType.GreaterThanOrEqual:
					return "op_GreaterThanOrEqual";
				case ExpressionType.LessThan:
					return "op_LessThan";
				case ExpressionType.LessThanOrEqual:
					return "op_LessThanOrEqual";
				case ExpressionType.Equal:
					return "op_Equality";
				case ExpressionType.NotEqual:
					return "op_Inequality";

				default:
					return null;
			}
		} // func GetOperationMethodName

		internal static Expression[] CreateDynamicArgs<TARG>(Expression instance, Type instanceType, TARG[] arguments, Func<TARG, Expression> getExpr, Func<TARG, Type> getType)
			where TARG : class
		{
			var dynArgs = new Expression[arguments.Length + 1];
			dynArgs[0] = Lua.EnsureType(instance, typeof(object));
			for (var i = 0; i < arguments.Length; i++)
				dynArgs[i + 1] = Convert(getExpr(arguments[i]), getType(arguments[i]), typeof(object), null); // should not generate a exception
			return dynArgs;
		} // func CreateDynamicArgs

		internal static Expression[] CreateDynamicArgs<TARG>(Expression instance, Type instanceType, TARG[] arguments, TARG setTo, Func<TARG, Expression> getExpr, Func<TARG, Type> getType)
			where TARG : class
		{
			var dynArgs = new Expression[arguments.Length + 2];
			dynArgs[0] = Lua.EnsureType(instance, typeof(object));
			for (var i = 0; i < arguments.Length; i++)
				dynArgs[i + 1] = Convert(getExpr(arguments[i]), getType(arguments[i]), typeof(object), null); // should not generate a exception
			dynArgs[dynArgs.Length - 1] = Convert(getExpr(setTo), getType(setTo), typeof(object), null); // should not generate a exception
			return dynArgs;
		} // func CreateDynamicArgs

		private static Expression ParseNumberExpression(Expression expr, Type type, Type toType)
			=> TryParseNumberExpression(expr, type, toType, out var result)
				? (Expression)result
				: throw (LuaEmitException)result;

		private static bool TryParseNumberExpression(Expression expr, Type type, Type toType, out object result)
		{
			if (!TryConvert(expr, type, typeof(string), null, out var arg0))
			{
				result = arg0;
				return false;
			}

			result = Lua.EnsureType(
				toType == typeof(object)
					? Expression.Call(Lua.ParseNumberObjectMethodInfo, (Expression)arg0)
					: Expression.Call(Lua.ParseNumberTypedMethodInfo, (Expression)arg0, Expression.Constant(toType))
				,
				toType
			);

			return true;
		} // func TryParseNumberExpression

		#endregion

		#region -- Emit Convert -------------------------------------------------------

		#region -- TryConvertCore -----------------------------------------------------

		private static Expression ConversionModule(LuaMemberAccess module)
			=> module?.Module ?? Expression.Constant(null, typeof(Assembly));

		private static bool TryConvertCore(Expression expr, Type toType, Func<Type, ConvertBinder> getDynamicConvertBinder, out object result, LuaMemberAccess module = null)
		{
			var fromType = expr.Type;

			// -- convert lua/dlr rules --
			if (fromType == toType)
			{
				result = expr;
				return true;
			}
			else if (fromType == typeof(LuaInteger) && (IsArithmeticType(toType) || toType == typeof(decimal) || toType.IsEnum || toType == typeof(char)))
			{
				var value = Expression.Field(expr, nameof(LuaInteger.Value));
				result = toType == typeof(long) ? value : toType == typeof(int) || toType == typeof(int?)
					? Expression.ConvertChecked(value, toType)
					: Expression.Convert(value, toType);
				return true;
			}
			else if (toType == typeof(LuaInteger) && IsArithmeticType(fromType))
			{
				result = Expression.New(typeof(LuaInteger).GetConstructor(new[] { typeof(long) }),
					fromType == typeof(long) ? expr : Expression.Convert(expr, typeof(long)));
				return true;
			}
			else if (fromType.IsByRefLike || toType.IsByRefLike)
			{
				result = Lua.EnsureType(expr, toType);
				return true;
			}
			else if (fromType == typeof(LuaResult) || fromType == typeof(LuaVarArg)) // LuaResult,LuaValues -> convert first value
			{
				if (toType == typeof(ILuaValues))
				{
					result = Expression.Convert(expr, toType);
					return true;
				}
				else
					return TryConvertCore(GetResultExpression(expr, 0), toType, getDynamicConvertBinder, out result, module);
			}
			else if (toType == typeof(LuaResult)) // type to LuaResult
			{
				result = Expression.Call(Lua.ResultFromValueMethodInfo, Lua.EnsureType(expr, typeof(object)));
				return true;
			}
			else if (getDynamicConvertBinder != null && IsDynamicType(fromType)) // dynamic type -> dynamic convert
			{
				result = DynamicExpression.Dynamic(getDynamicConvertBinder(toType), toType, Lua.EnsureType(expr, typeof(object)));
				return true;
			}

			// -- special rules --
			var fromTypeInfo = fromType.GetTypeInfo();
			var toTypeInfo = toType.GetTypeInfo();
			if (toType == typeof(object) || toTypeInfo.IsAssignableFrom(fromTypeInfo)) // Type is assignable
			{
				result = Lua.EnsureType(expr, toType);
				return true;
			}
			else if (toType == typeof(bool)) // we need a true or false
			{
				if (fromType.GetTypeInfo().IsValueType)
				{
					result = Expression.Constant(true);
					return true;
				}
				else
				{
					result = Expression.NotEqual(Lua.EnsureType(expr, fromType), Expression.Constant(null, fromType)); // todo: call BinaryOperation?
					return true;
				}
			}
			else if (toType == typeof(string)) // convert to a string
			{
				if (fromType == typeof(bool))
				{
					result = Expression.Condition(expr, Expression.Constant("true"), Expression.Constant("false"));
					return true;
				}
				else
				{
					// try find a conversion (implicit or explicit)
					if (TryConvertWithOperator(expr, fromType, toType, getDynamicConvertBinder, out result, module))
						return true;

					// just call to string or specialized to string
					result = Expression.Call(Lua.RtConvertToStringMethodInfo,
						Lua.EnsureType(expr, typeof(object))
					);
					return true;
				}
			}
			else if (fromType == typeof(string))
			{
				if (IsArithmeticType(toType) && !toTypeInfo.IsEnum) // we expect a string and have a number
				{
					return TryParseNumberExpression(expr, fromType, toType, out result);
				}
				else if (toType == typeof(char)) // char
				{
					result = Expression.Property(Lua.EnsureType(expr, fromType), Lua.StringItemPropertyInfo, Expression.Constant(0)); // todo: fix Length == 0?
					return true;
				}
				else if (toTypeInfo.IsEnum)
				{
					result = Expression.Call(Lua.EnumParseMethodInfo,
						Expression.Constant(toType),
						expr
					);
					return true;
				}
				else if (FindParseMethod(toType, module, out var withCultureInfo) is MethodInfo methodInfo)
				{
					result = withCultureInfo
						? Expression.Call(methodInfo, expr, Expression.Property(null, Lua.CultureInvariantPropertyInfo))
						: Expression.Call(methodInfo, expr);
					return true;
				}
			}
			else if (toTypeInfo.BaseType == typeof(MulticastDelegate) && toTypeInfo.BaseType == fromTypeInfo.BaseType)
			{
				result = Expression.Convert(
					Expression.Call(Lua.ConvertDelegateMethodInfo,
						Expression.Constant(toType, typeof(Type)),
						Expression.Convert(expr, typeof(Delegate))
					),
					toType
				);
				return true;
			}
			else if (fromType.IsArray && toType.IsArray)
			{
				result = Expression.Convert(
					Expression.Call(Lua.ConvertArrayMethodInfo,
						Expression.Convert(expr, typeof(Array)),
						Expression.Constant(toType.GetElementType()), ConversionModule(module)
					),
					toType
				);
				return true;
			}

			// -- default fallback --
			if (TryConvertWithOperator(expr, fromType, toType, getDynamicConvertBinder, out result, module))
				return true;

			try
			{
				// Expression.Convert can discover an operator even if lookup rejected it.
				var conversion = Expression.Convert(expr, toType);
				if (conversion.Method == null || LuaMemberAccess.CanAccess(conversion.Method, module))
				{
					result = conversion;
					return true;
				}
			}
			catch (InvalidOperationException)
			{
				// The expression API reports a missing built-in conversion by throwing.
			}
			result = new LuaEmitException(LuaEmitException.ConversationNotDefined, fromType.Name, toType.Name);
			return false;
		} // func TryConvertCore

		#endregion

		public static Expression ConvertToSingleResultExpression(Expression expr, Type fromType, Type toType, Func<Type, ConvertBinder> getDynamicConvertBinder)
		{
			// Keep a dynamic source out of a DLR call site returning a view.
			if (toType.IsByRefLike)
				return expr;

			// A reference conversion must preserve both the box and its permissions.
			// Converting to the limit type first would unbox and then rebox the value.
			if (expr.Type == typeof(object) && fromType?.IsValueType == true)
			{
				if (toType == typeof(object) || toType == typeof(LuaResult))
					return expr;
				if (!toType.IsValueType && toType.IsAssignableFrom(fromType))
					return Expression.Convert(expr, toType);
			}

			if (fromType != null && expr.Type != fromType)
				expr = Expression.Convert(expr, fromType);

			if (getDynamicConvertBinder != null)
			{
				if (expr.Type == typeof(LuaResult) && !typeof(ILuaValues).IsAssignableFrom(toType)) // shortcut for LuaResult ==> expr[0]
				{
					if (expr is MethodCallExpression call && call.Method == Lua.ResultFromValueMethodInfo)
						return ConvertToSingleResultExpression(call.Arguments[0], null, toType, getDynamicConvertBinder);
					if (expr.NodeType == ExpressionType.New) // new LuaResult(?)
					{
						var newExpression = (NewExpression)expr;
						if (newExpression.Constructor == Lua.ResultConstructorInfoArgN)
							return ConvertToSingleResultExpression(newExpression.Arguments.First(), null, toType, getDynamicConvertBinder);
					}
					else if (expr.NodeType == ExpressionType.Dynamic) // (LuaResult)?
					{
						var dynamicExpression = (DynamicExpression)expr;
						if (dynamicExpression.Binder is ConvertBinder)
							return ConvertToSingleResultExpression(DynamicExpression.Dynamic(getDynamicConvertBinder(toType), toType, dynamicExpression.Arguments.First()), null, toType, getDynamicConvertBinder);
					}

					return GetResultExpression(expr, 0); // is forced by default
				}
				else if (expr.Type == typeof(object) && expr.NodeType == ExpressionType.Dynamic) // wrap dynamic Invokes
				{
					var exprDynamic = (DynamicExpression)expr;
					if (exprDynamic.Binder is InvokeBinder or InvokeMemberBinder or LuaModuleBinder { Binder: InvokeBinder or InvokeMemberBinder }) // convert the result of a invoke to object
						return ConvertToSingleResultExpression(DynamicExpression.Dynamic(getDynamicConvertBinder(toType), toType, expr), null, toType, getDynamicConvertBinder);
					else if (exprDynamic.Binder is ConvertBinder && exprDynamic.Type != toType)
						return ConvertToSingleResultExpression(DynamicExpression.Dynamic(getDynamicConvertBinder(toType), toType, exprDynamic.Arguments.First()), null, toType, getDynamicConvertBinder);

					// fall to forceType
				}
			}

			return expr;
		} // func ConvertToSingleResultExpression

		public static bool TryConvert(Expression expr, Type fromType, Type toType, Func<Type, ConvertBinder> getDynamicConvertBinder, out object result, LuaMemberAccess module = null)
			=> TryConvertCore(ConvertToSingleResultExpression(expr, fromType, toType, getDynamicConvertBinder), toType, getDynamicConvertBinder, out result, module);

		public static Expression Convert(Expression expr, Type fromType, Type toType, Func<Type, ConvertBinder> getDynamicConvertBinder)
			=> TryConvertCore(ConvertToSingleResultExpression(expr, fromType, toType, getDynamicConvertBinder), toType, getDynamicConvertBinder, out var result)
				? (Expression)result
				: throw (LuaEmitException)result;

		public static Expression ConvertWithRuntime(Lua lua, Expression expr, Type fromType, Type toType, LuaMemberAccess module = null)
		{
			var getDynamicConvertBinder = lua == null ? null : new Func<Type, ConvertBinder>(lua.GetConvertBinder);
			if (!TryConvert(expr, fromType, toType, getDynamicConvertBinder, out var result, module))
				throw (LuaEmitException)result;

			// Single-result conversion may have already emitted the final dynamic cast.
			return result is DynamicExpression { Binder: Lua.LuaConvertBinder binder } call
				&& toType != typeof(object) && toType != typeof(LuaResult) && module?.Module is Expression identity
				? LuaModuleBinder.Dynamic(identity, binder, call.Arguments)
				: (Expression)result;
		} // func ConvertWithRuntime

		private static bool TryConvertWithOperator(Expression target, Type targetType, Type toType, Func<Type, ConvertBinder> getDynamicConvertBinder, out object result, LuaMemberAccess module = null)
		{
			bool Apply(Expression source, MethodInfo conversion, out object converted)
			{
				if (conversion == null)
				{
					converted = null;
					return false;
				}
				var parameterType = conversion.GetParameters()[0].ParameterType;
				if (!TryConvertCore(source, parameterType, getDynamicConvertBinder, out converted, module))
					return false;
				var expr = Expression.Convert((Expression)converted, conversion.ReturnType, conversion);
				return TryConvertCore(expr, toType, getDynamicConvertBinder, out converted, module);
			}

			target = Lua.EnsureType(target, targetType);
			if (targetType != typeof(LuaInteger))
				return Apply(target, FindConvertOperator(targetType, toType, module), out result);

			var narrow = FindConvertOperator(typeof(int), toType, module);
			var wide = FindConvertOperator(typeof(long), toType, module);
			// A lone conversion from int uses the checked argument conversion.
			if (narrow == null || wide == null || narrow == wide)
				return Apply(target, narrow ?? wide, out result);
			if (target is ConstantExpression { Value: LuaInteger literal })
				return Apply(target, FitsInt32(literal) ? narrow : wide, out result);

			// Evaluate a computed argument once, even when both conversions exist.
			var value = Expression.Variable(typeof(LuaInteger), "#integer");
			if (!Apply(value, narrow, out result))
				return false;
			var small = (Expression)result;
			if (!Apply(value, wide, out result))
				return false;
			result = Expression.Block(new[] { value }, Expression.Assign(value, target),
				Expression.Condition(IsInt32Argument(value), small, (Expression)result));
			return true;
		} // func TryConvertWithOperator

		private static bool TryConvertWithRuntime(Lua lua, ref Expression expr, ref Type fromType, Type toType, LuaMemberAccess module = null)
		{
			var getDynamicConvertBinder = lua == null ? null : new Func<Type, ConvertBinder>(lua.GetConvertBinder);
			if (TryConvertCore(ConvertToSingleResultExpression(expr, fromType, toType, getDynamicConvertBinder), toType, getDynamicConvertBinder, out var result, module))
			{
				expr = (Expression)result;
				fromType = toType;
				return true;
			}
			else
				return false;
		} // func TryConvertWithRuntime

		public static Expression GetResultExpression(Expression target, int index)
		{
			return Expression.Call(typeof(LuaEmit), nameof(GetArgument), null,
				Lua.EnsureType(target, typeof(ILuaValues)), Expression.Constant(index));
		} // func GetResultExpression

		// BindParameter stores both result lists and one-based Lua varargs
		// behind ILuaValues. Preserve the actual list's indexing convention.
		private static object GetArgument(ILuaValues values, int index)
			=> values is LuaResult r ? r.Raw(index) : values[values is LuaVarArg ? index + 1 : index];

		private const string StringSpanError = "A scoped view 'ReadOnlySpan<char>' requires a string.";

		private static ReadOnlySpan<char> GetStringSpan(object value)
			=> value is string text ? text.AsSpan() : throw new LuaRuntimeException(StringSpanError, 1, true);

		// Only the string travels in a result list. An omitted optional argument
		// supplies the default span, while an explicit nil is still a type error.
		private static ReadOnlySpan<char> GetStringSpanArgument(ILuaValues values, int index, bool optional)
			=> optional && index >= values.Count ? default : GetStringSpan(GetArgument(values, index));

		private static Expression GetResultExpression(Lua lua, Expression target, int index, Type returnType, ParameterInfo parameter, LuaMemberAccess module)
		{
			if (returnType == typeof(ReadOnlySpan<char>))
				return Expression.Call(typeof(LuaEmit), nameof(GetStringSpanArgument), null, target,
					Expression.Constant(index), Expression.Constant(parameter.IsOptional));

			Expression getExpression = Expression.Call(typeof(LuaEmit), nameof(GetArgument), null, target, Expression.Constant(index));
			getExpression = Expression.Coalesce(getExpression, GetDefaultParameterExpression(parameter, returnType));

			// convert to return type
			return ConvertWithRuntime(lua, getExpression, getExpression.Type, returnType, module);
		} // func GetResultExpression

		#endregion

		#region -- Emit Unary Operation -----------------------------------------------

		public static Expression UnaryOperationExpression(Lua lua, ExpressionType op, Expression expr, Type type, bool forParse, Expression module = null, LuaMemberAccess access = null)
		{
			if (op == ExpressionType.Not)
			{
				return Expression.Not(ConvertWithRuntime(lua, expr, type, typeof(bool)));
			}
			else if (op == ExpressionType.ArrayLength)
			{
				if (IsDynamicType(type))
					return Expression.Call(typeof(Lua), nameof(Lua.LuaLength), null, Lua.EnsureType(expr, typeof(object)),
						module ?? Expression.Default(typeof(Assembly)), Expression.Constant(lua?.IntegerType == LuaIntegerType.Int64));
				var length = type.IsArray
					? (Expression)Expression.ArrayLength(Lua.EnsureType(expr, type))
					: Expression.Call(Lua.RuntimeLengthMethodInfo, Lua.EnsureType(expr, typeof(object)), module ?? Expression.Default(typeof(Assembly)));
				return lua?.IntegerType == LuaIntegerType.Int64 ? ConvertWithRuntime(lua, length, typeof(int), typeof(LuaInteger)) : length;
			}
			else if (forParse && IsDynamicType(type))
				return LuaModuleBinder.Dynamic(module, lua.GetUnaryOperationBinary(op), new[] { ConvertWithRuntime(lua, expr, type, typeof(object)) });
			else
			{
				switch (op)
				{
					case ExpressionType.OnesComplement:
					case ExpressionType.Negate:
						return UnaryOperationArithmeticExpression(lua, op, expr, type, access);
					default:
						return Expression.MakeUnary(op, Lua.EnsureType(expr, type), type);
				}
			}
		} // func UnaryOperationExpression

		#endregion

		#region -- Emit Binary Operation ----------------------------------------------

		internal static bool IsLuaNumber(Type type)
			=> type == typeof(LuaInteger) || type.IsPrimitive && IsArithmeticType(type);

		// Unknown CLR types still participate in operator overload resolution. Lua numbers
		// share one equality category regardless of their storage type.
		internal static Type LuaEqualityType(Type type)
		{
			if (type == typeof(string) || type == typeof(bool) || type == typeof(LuaThread))
				return type;
			if (IsLuaNumber(type))
				return typeof(double);
			if (typeof(LuaTable).IsAssignableFrom(type))
				return typeof(LuaTable);
			if (typeof(Delegate).IsAssignableFrom(type) || typeof(ILuaMethod).IsAssignableFrom(type))
				return typeof(Delegate);
			return null;
		}

		internal static bool DifferentLuaTypes(Type left, Type right)
			=> left != right && LuaEqualityType(left) is Type a && LuaEqualityType(right) is Type b && a != b;

		public static Expression BinaryOperationExpression(Lua lua, ExpressionType op, Expression expr1, Type type1, Expression expr2, Type type2, bool forParse, Expression module = null, LuaMemberAccess access = null)
		{
			if (op == ExpressionType.OrElse || op == ExpressionType.AndAlso) // and, or are conditions no operations
				return BinaryOperationConditionExpression(lua, op, expr1, type1, expr2, type2);
			else if (TryBinaryOperationNullCompareExpression(op, expr1, type1, expr2, type2, out var expr)) // null compares
				return expr;
			else if (forParse && (IsDynamicType(type1) || IsDynamicType(type2))) // is one of the type a dynamic type, than make a dynamic expression
				return BinaryOperationDynamicExpression(lua, op, expr1, type1, expr2, type2, module);
			else if (op is ExpressionType.Equal or ExpressionType.NotEqual && type1 == type2 && LuaStruct.IsStruct(type1))
			{
				// Ordinary equality uses the struct's value contract even for distinct writable boxes.
				var same = Expression.Call(Lua.ObjectEqualsMethodInfo,
					Expression.Convert(expr1, typeof(object)), Expression.Convert(expr2, typeof(object)));
				return op == ExpressionType.Equal ? same : Expression.Not(same);
			}
			else if (op is ExpressionType.Equal or ExpressionType.NotEqual && DifferentLuaTypes(type1, type2))
			{
				// Different reference types can both contain nil.
				if (!type1.IsValueType && !type2.IsValueType)
				{
					var same = Expression.ReferenceEqual(Lua.EnsureType(expr1, typeof(object)), Lua.EnsureType(expr2, typeof(object)));
					return op == ExpressionType.Equal ? same : Expression.Not(same);
				}

				// Evaluate both operands in order even when their types determine the result.
				return Expression.Block(expr1, expr2, Expression.Constant(op == ExpressionType.NotEqual));
			}
			else
				return BinaryOperationArithmeticExpression(lua, op, expr1, type1, expr2, type2, type1, type2, access);
		} // func BinaryOperationExpression

		#endregion

		#region -- BinaryOperationDynamicExpression -----------------------------------

		private static Expression BinaryOperationDynamicExpression(Lua lua, ExpressionType op, Expression expr1, Type type1, Expression expr2, Type type2, Expression module)
		{
			return LuaModuleBinder.Dynamic(module, lua.GetBinaryOperationBinder(op), new[]
			{
				ConvertWithRuntime(lua, expr1, type1, typeof(object)),
				ConvertWithRuntime(lua, expr2, type2, typeof(object))
			});
		} // func BinaryOperationDynamicExpression

		#endregion

		#region -- Emit Binary Condition Operator -------------------------------------

		private static Expression BinaryOperationConditionExpression(Lua lua, ExpressionType op, Expression expr1, Type type1, Expression expr2, Type type2)
		{
			Type typeOp;
			if (type1 == type2)
				typeOp = type1;
			else if (TypesMatch(type1, type2, out var match) && match == MemberMatchValue.Exact)
				typeOp = type1;
			else if (TypesMatch(type2, type1, out match) && match == MemberMatchValue.Exact)
				typeOp = type2;
			else
				typeOp = typeof(object);

			// create condition
			var typeVariable = expr1.Type;
			if (typeVariable == typeof(LuaResult))
				typeVariable = typeof(object);

			var exprTmp = Expression.Variable(typeVariable);
			Expression exprCondition;

			// Create a condition to follow lua language rules
			if (op == ExpressionType.AndAlso)
			{
				exprCondition = Expression.Condition(
					ConvertWithRuntime(lua, exprTmp, exprTmp.Type, typeof(bool)),
					ConvertWithRuntime(lua, expr2, type2, typeOp),
					ConvertWithRuntime(lua, exprTmp, exprTmp.Type, typeOp)
				);
			}
			else if (op == ExpressionType.OrElse)
			{
				exprCondition = Expression.Condition(
					ConvertWithRuntime(lua, exprTmp, exprTmp.Type, typeof(bool)),
					ConvertWithRuntime(lua, exprTmp, exprTmp.Type, typeOp),
					ConvertWithRuntime(lua, expr2, type2, typeOp)
				);
			}
			else
				throw new InvalidOperationException();

			return Expression.Block(typeOp,
				new ParameterExpression[] { exprTmp },
				Expression.Assign(exprTmp, ConvertWithRuntime(lua, expr1, expr1.Type, exprTmp.Type)),
				exprCondition
			);
		} // func BinaryOperationConditionExpression

		#endregion

		#region -- Emit Binary Compare Equalable helper -------------------------------

		private static bool TestParameter(ParameterInfo[] parameters, params Type[] args)
		{
			if (parameters.Length != args.Length)
				return false;

			for (var i = 0; i < parameters.Length; i++)
			{
				if (parameters[i].ParameterType != args[i])
					return false;
			}

			return true;
		} // func TestParameter

		// A conversion to an interface can preserve either operand's original box.
		private static Expression ProtectOperand(Expression value)
			=> value.Type.IsValueType ? value : Expression.Convert(
				Expression.Call(typeof(LuaStruct), nameof(LuaStruct.CopySnapshot), null, value), value.Type);

		private static Expression BinaryOperationCompareToExpression(Lua lua, Type compareInterface, ExpressionType op, Expression expr1, Type type1, Expression expr2, Type type2)
		{
			var compareMethodInfo = (
				from mi in compareInterface.GetTypeInfo().DeclaredMethods
				where mi.IsPublic && !mi.IsStatic && mi.Name == "CompareTo" && mi.ReturnType == typeof(int)
				select mi
			).FirstOrDefault();

			return Expression.MakeBinary(op,
				Expression.Call(
					ProtectOperand(ConvertWithRuntime(null, expr1, type1, compareInterface)),
					compareMethodInfo,
					ProtectOperand(ConvertWithRuntime(lua, expr2, type2, compareMethodInfo.GetParameters()[0].ParameterType))
				),
				Expression.Constant(0, typeof(int))
			);
		} // func BinaryOperationCompareToExpression

		private static Expression BinaryOperationEqualableToExpression(Lua lua, Type equalableInterface, ExpressionType op, Expression expr1, Type type1, Expression expr2, Type type2)
		{
			var equalableInterfaceTypeInfo = equalableInterface.GetTypeInfo();
			var typeParam = equalableInterfaceTypeInfo.GenericTypeArguments[0];

			var equalsMethodInfo = (
				from mi in equalableInterfaceTypeInfo.DeclaredMethods
				where mi.IsPublic && !mi.IsStatic && mi.Name == "Equals" && TestParameter(mi.GetParameters(), typeParam)
				select mi
			).FirstOrDefault();

			Expression expr = Expression.Call(
				ProtectOperand(ConvertWithRuntime(null, expr1, type1, equalableInterface)),
				equalsMethodInfo,
				ProtectOperand(ConvertWithRuntime(lua, expr2, type2, typeParam))
			);
			return op == ExpressionType.NotEqual ? Expression.Not(expr) : expr;
		} // func BinaryOperationCompareToExpression

		private static Expression CompareLuaInteger(Lua lua, ExpressionType op, Expression expr1, Type type1, Expression expr2, Type type2)
		{
			var reversed = type1 == typeof(LuaInteger);
			var hostType = reversed ? type2 : type1;
			var acceptsInt = typeof(IComparable<int>).IsAssignableFrom(hostType);
			var acceptsLong = typeof(IComparable<long>).IsAssignableFrom(hostType);
			if (!acceptsInt && !acceptsLong)
				return null;

			// Evaluate in source order before testing the range or reversing the call.
			var left = Expression.Variable(expr1.Type);
			var right = Expression.Variable(expr2.Type);
			var number = reversed ? left : right;
			Expression Compare(Type contract)
				=> BinaryOperationCompareToExpression(lua, contract, reversed ? ReverseComparison(op) : op,
					reversed ? right : left, hostType, number, typeof(LuaInteger));

			var comparison = acceptsInt && acceptsLong
				? Expression.Condition(IsInt32Argument(number), Compare(typeof(IComparable<int>)), Compare(typeof(IComparable<long>)))
				: Compare(acceptsInt ? typeof(IComparable<int>) : typeof(IComparable<long>));
			return Expression.Block(new[] { left, right }, Expression.Assign(left, expr1), Expression.Assign(right, expr2), comparison);
		}

		private static Type GetComparableInterface(Type type1, Type type2, ref bool isExact)
		{
			Type compareInterface = null;
			foreach (var typeTest in type1.GetTypeInfo().ImplementedInterfaces)
			{
				if (compareInterface == null && typeTest == typeof(IComparable) &&
					TypesMatch(type1, type2, out var match, false))
				{
					isExact = match == MemberMatchValue.Exact;
					return typeTest;
				}

				else if (!isExact && IsGenericCompare(typeTest))
				{
					var p = typeTest.GenericTypeArguments[0];
					if (TypesMatch(p, type2, out match, false))
					{
						isExact = match == MemberMatchValue.Exact;
						compareInterface = typeTest;
						if (isExact)
							break;
					}
				}
			}
			return compareInterface;
		} // func GetComparableInterface

		private static bool IsGenericCompare(Type type)
			=> type.IsConstructedGenericType && type.GetGenericTypeDefinition() == typeof(IComparable<>);

		private static Type GetEqualableInterface(Type type1, Type Type2, ref bool isExact)
		{
			Type equalableInterface = null;
			foreach (var typeTest in type1.GetTypeInfo().ImplementedInterfaces)
			{
				if (!isExact && typeTest.IsConstructedGenericType && typeTest.GetGenericTypeDefinition() == typeof(IEquatable<>))
				{
					var p = typeTest.GenericTypeArguments[0];
					if (TypesMatch(p, Type2, out var match, false))
					{
						isExact = match == MemberMatchValue.Exact;
						equalableInterface = typeTest;
						if (isExact)
							break;
					}
				}
			}
			return equalableInterface;
		} // func GetEqualableInterface

		#endregion

		#region -- Emit Arithmetic Expression -----------------------------------------

		private static bool IsNumericOperand(Type type)
			=> IsArithmeticType(type) || type == typeof(decimal) || type == typeof(char);

		// Arithmetic can use an implicit conversion followed by a standard promotion.
		// Resolve the conversion at its declared width before choosing a common type.
		private static MethodInfo FindImplicitNumber(Type type, LuaMemberAccess access, Type target = null)
		{
			MethodInfo conversion = null;
			foreach (var method in LuaType.GetType(type).EnumerateMembers<MethodInfo>(LuaMethodEnumerate.Static, csImplicit, false, access))
			{
				if (!method.IsSpecialName || !IsNumericOperand(method.ReturnType) || method.ReturnType.IsEnum)
					continue;
				var parameters = method.GetParameters();
				if (parameters.Length != 1 || !parameters[0].ParameterType.IsAssignableFrom(type))
					continue;

				if (method.ReturnType == target)
					return method;
				if (conversion == null || ClrOverload.CanConvert(method.ReturnType, conversion.ReturnType))
					conversion = method;
			}
			return conversion;
		}

		private static Expression UnaryOperationArithmeticExpression(Lua lua, ExpressionType op, Expression expr, Type type, LuaMemberAccess access)
		{
			if (!IsNumericOperand(type))
			{
				var members = LuaType.GetType(type).EnumerateMembers<MethodInfo>(LuaMethodEnumerate.Static, GetOperationMethodName(op), false, access);
				var method = FindMethod(members, new CallInfo(1), null, new[] { type }, t => t, false);
				if (method != null)
					return Expression.Call(method, ConvertWithRuntime(lua, expr, type, method.GetParameters()[0].ParameterType, access));

				if (lua != null && type == typeof(string))
					return DynamicExpression.Dynamic(lua.GetUnaryOperationBinary(op), typeof(object), ParseNumberExpression(expr, type, typeof(object)));

				var conversion = FindImplicitNumber(type, access);
				if (conversion == null || op == ExpressionType.OnesComplement && !IsIntegerType(GetTypeCode(conversion.ReturnType)) && conversion.ReturnType != typeof(char))
					throw new LuaEmitException(LuaEmitException.OperatorNotDefined, op, String.Empty, type.Name);

				expr = Expression.Call(conversion, Lua.EnsureType(expr, type));
				type = conversion.ReturnType;
			}

			var operand = type.IsEnum ? Enum.GetUnderlyingType(type) : type;
			if (op == ExpressionType.OnesComplement && operand == typeof(decimal) ||
				op == ExpressionType.Negate && operand == typeof(ulong))
				throw new LuaEmitException(LuaEmitException.OperatorNotDefined, op, String.Empty, type.Name);

			var promoted = op == ExpressionType.Negate && operand == typeof(uint) ? typeof(long)
				: op == ExpressionType.Negate && (IsFloatType(GetTypeCode(operand)) || operand == typeof(decimal)) ? operand
				: LiftIntegerType(operand);
			Expression result = Expression.MakeUnary(op, ConvertWithRuntime(lua, expr, type, promoted), promoted);
			return type.IsEnum || type == typeof(LuaInteger)
				? ConvertWithRuntime(lua, result, promoted, type)
				: result;
		}

		private static long ShiftInteger(double number)
		{
			if (number >= long.MinValue && number < -(double)long.MinValue && Math.Truncate(number) == number)
				return (long)number;
			throw new LuaRuntimeException("number has no integer representation", 1, true);
		}

		// Check the conversions inside the call so both operand expressions run first.
		private static long LuaShift(double value, long count, int width, bool right)
			=> LuaShift(ShiftInteger(value), count, width, right);

		private static long LuaShift(long value, double count, int width, bool right)
			=> LuaShift(value, ShiftInteger(count), width, right);

		private static long LuaShift(double value, double count, int width, bool right)
			=> LuaShift(ShiftInteger(value), ShiftInteger(count), width, right);

		private static long LuaShift(long value, long count, int width, bool right)
		{
			// Check before negating or narrowing. CLR shifts mask the count, Lua shifts discard all bits.
			if (count <= -width || count >= width)
				return 0;

			var distance = right ? -(int)count : (int)count;
			if (distance >= 0)
				return value << distance;

			// Remove sign extension from narrower Lua integers before shifting in zeros.
			var bits = (ulong)value & (ulong.MaxValue >> (64 - width));
			return (long)(bits >> -distance);
		}

		// DivRem truncates toward zero. Subtract one for negative, nonintegral quotients.
		// Negation handles the minimum signed integer divided by -1 without trapping.
		private static decimal LuaFloorDivide(decimal x, decimal y)
			=> decimal.Floor(x / y);

		private static int LuaFloorDivide(int x, int y)
		{
			if (y == 0)
				throw new LuaRuntimeException("attempt to divide by zero", 1, true);
			if (y == -1)
				return unchecked(-x);
			var (q, r) = Math.DivRem(x, y);
			return r != 0 && (x ^ y) < 0 ? q - 1 : q;
		}

		private static long LuaFloorDivide(long x, long y)
		{
			if (y == 0)
				throw new LuaRuntimeException("attempt to divide by zero", 1, true);
			if (y == -1)
				return unchecked(-x);
			var (q, r) = Math.DivRem(x, y);
			return r != 0 && (x ^ y) < 0 ? q - 1 : q;
		}

		private static float LuaFloorDivide(float x, float y)
			=> MathF.Floor(x / y);

		private static double LuaFloorDivide(double x, double y)
			=> Math.Floor(x / y);

		// Lua uses floor division. Only a nonzero remainder with the wrong sign needs adjustment.
		// Handle -1 before CLR remainder to avoid overflow for the minimum signed integer.
		private static long LuaModulo(long x, long y)
		{
			if (y == 0)
				throw new LuaRuntimeException("attempt to perform 'n%0'", 1, true);
			if (y == -1)
				return 0;
			var r = x % y;
			return r != 0 && (r ^ y) < 0 ? r + y : r;
		}

		// Compare signs directly to preserve signed zero and avoid underflow for tiny operands.
		private static float LuaModulo(float x, float y)
		{
			var r = x % y;
			return (r > 0 && y < 0) || (r < 0 && y > 0) ? r + y : r;
		}

		private static double LuaModulo(double x, double y)
		{
			var r = x % y;
			return (r > 0 && y < 0) || (r < 0 && y > 0) ? r + y : r;
		}

		// Lua compares the integer exactly, even beyond the precision of a double.
		// The upper bounds are exclusive because fitting the largest integer into a
		// double would round it up to that bound.
		internal static bool IsExactInteger(double f)
			=> f >= long.MinValue && f < -(double)long.MinValue && double.IsInteger(f);

		internal static bool EqualNumbers(long i, double f)
			=> IsExactInteger(f) && i == (long)f;

		internal static bool EqualNumbers(ulong i, double f)
			=> f >= 0 && f < 18_446_744_073_709_551_616.0 && double.IsInteger(f) && i == (ulong)f;

		internal static bool EqualNumbers(long i, ulong u)
			=> i >= 0 && (ulong)i == u;

		// Preserve the original expression evaluation order for reversed operands.
		private static bool EqualNumbers(double f, long i) => EqualNumbers(i, f);
		private static bool EqualNumbers(double f, ulong i) => EqualNumbers(i, f);
		private static bool EqualNumbers(ulong u, long i) => EqualNumbers(i, u);

		// Avoid rounding i to the nearest double above 2^53. Check the range
		// before conversion, including the first double above long.MaxValue.
		internal static bool Ordered(long i, double f, ExpressionType op) => op switch
		{
			ExpressionType.LessThan => f >= -(double)long.MinValue || f >= long.MinValue && i < (long)Math.Ceiling(f),
			ExpressionType.LessThanOrEqual => f >= -(double)long.MinValue || f >= long.MinValue && i <= (long)Math.Floor(f),
			ExpressionType.GreaterThan => f < long.MinValue || f < -(double)long.MinValue && i > (long)Math.Floor(f),
			ExpressionType.GreaterThanOrEqual => f < long.MinValue || f < -(double)long.MinValue && i >= (long)Math.Ceiling(f),
			_ => throw new ArgumentOutOfRangeException(nameof(op))
		};

		// Reverse the comparison only after the operands have been evaluated.
		private static bool Ordered(double f, long i, ExpressionType op) => Ordered(i, f, ReverseComparison(op));

		private static ExpressionType ReverseComparison(ExpressionType op) => op switch
		{
			ExpressionType.LessThan => ExpressionType.GreaterThan,
			ExpressionType.LessThanOrEqual => ExpressionType.GreaterThanOrEqual,
			ExpressionType.GreaterThan => ExpressionType.LessThan,
			ExpressionType.GreaterThanOrEqual => ExpressionType.LessThanOrEqual,
			_ => throw new ArgumentOutOfRangeException(nameof(op))
		};

		private static Type EqualityOperandType(LuaEmitTypeCode type)
			=> IsFloatType(type) ? typeof(double) : type == LuaEmitTypeCode.UInt64 ? typeof(ulong) : typeof(long);

		private static Type PromoteNumbers(ExpressionType op, Type left, Type right)
		{
			var a = GetTypeCode(left);
			var b = GetTypeCode(right);
			bool Has(LuaEmitTypeCode code) => a == code || b == code;
			bool signed = IsIntegerType(a) && (a & LuaEmitTypeCode.UnsignedFlag) == 0
				|| IsIntegerType(b) && (b & LuaEmitTypeCode.UnsignedFlag) == 0;

			if (Has(LuaEmitTypeCode.Decimal))
			{
				if (IsFloatType(a) || IsFloatType(b))
					throw new LuaEmitException(LuaEmitException.OperatorNotDefined, op, left.Name, right.Name);
				return typeof(decimal);
			}
			if (Has(LuaEmitTypeCode.Double))
				return typeof(double);
			if (Has(LuaEmitTypeCode.Single))
				return typeof(float);
			if (Has(LuaEmitTypeCode.UInt64))
			{
				if (signed)
					throw new LuaEmitException(LuaEmitException.OperatorNotDefined, op, left.Name, right.Name);
				return typeof(ulong);
			}
			if (Has(LuaEmitTypeCode.Int64))
				return typeof(long);
			if (Has(LuaEmitTypeCode.UInt32))
				return signed ? typeof(long) : typeof(uint);
			return typeof(int);
		}

		private static Expression NumericOperation(Lua lua, ExpressionType op, Expression expr1, Type source1, Expression expr2, Type source2,
			LuaMemberAccess access, MethodInfo conversion1 = null, MethodInfo conversion2 = null)
		{
			var type1 = conversion1?.ReturnType ?? source1;
			var type2 = conversion2?.ReturnType ?? source2;
			var implicitConversion = conversion1 != null || conversion2 != null;
			var tc1 = GetTypeCode(type1);
			var tc2 = GetTypeCode(type2);
			var luaOperand = type1 == typeof(LuaInteger) || type2 == typeof(LuaInteger);
			var floating = IsFloatType(tc1) || IsFloatType(tc2);
			var shift = op is ExpressionType.LeftShift or ExpressionType.RightShift;
			var bitwise = op is ExpressionType.And or ExpressionType.ExclusiveOr or ExpressionType.Or;
			var comparison = op is ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan
				or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual;

			Expression Operand(Expression expr, Type source, MethodInfo conversion, Type target)
			{
				if (conversion == null)
					return ConvertWithRuntime(lua, expr, source, target);

				// Once the other operand fixes the result width, an exact conversion
				// wins over widening the initially selected numeric conversion.
				if (conversion.ReturnType != target)
					conversion = FindImplicitNumber(source, access, target);
				var value = Expression.Call(conversion, Lua.EnsureType(expr, source));
				return ConvertWithRuntime(lua, value, value.Type, target);
			}
			Expression Left(Type target) => Operand(expr1, source1, conversion1, target);
			Expression Right(Type target) => Operand(expr2, source2, conversion2, target);

			if (op == ExpressionType.Power)
				return Expression.Power(Left(typeof(double)), Right(typeof(double)));

			if ((shift || bitwise) && (type1 == typeof(decimal) || type2 == typeof(decimal) || implicitConversion && floating))
				throw new LuaEmitException(LuaEmitException.OperatorNotDefined, op, type1.Name, type2.Name);

			if (shift && lua != null && (luaOperand || floating || lua.IntegerType != LuaIntegerType.Int64))
			{
				var integer = Lua.GetIntegerType(lua.NumberType);
				var width = integer == typeof(long) ? 64 : integer == typeof(int) ? 32 : 16;
				var result = Expression.Call(typeof(LuaEmit), nameof(LuaShift), null,
					Left(IsFloatType(tc1) ? typeof(double) : typeof(long)),
					Right(IsFloatType(tc2) ? typeof(double) : typeof(long)),
					Expression.Constant(width), Expression.Constant(op == ExpressionType.RightShift));
				return ConvertWithRuntime(lua, result, typeof(long),
					integer == typeof(long) && luaOperand && !IsFloatType(tc1) && type1 != typeof(long) ? typeof(LuaInteger) : integer);
			}

			Type promoted;
			if (shift)
			{
				if (tc2 is LuaEmitTypeCode.UInt32 or LuaEmitTypeCode.Int64 or LuaEmitTypeCode.UInt64)
					throw new LuaEmitException(LuaEmitException.OperatorNotDefined, op, type1.Name, type2.Name);
				promoted = LiftIntegerType(type1.IsEnum ? Enum.GetUnderlyingType(type1) : type1);
			}
			else if (comparison)
			{
				promoted = type1 == typeof(decimal) || type2 == typeof(decimal) || type1 == typeof(char) || type2 == typeof(char)
					? PromoteNumbers(op, type1, type2)
					: LiftType(type1, tc1, type2, tc2, false);
				if (promoted == typeof(LuaInteger))
					promoted = typeof(long);
				if (promoted.IsEnum)
					promoted = Enum.GetUnderlyingType(promoted);

				// Widen to double for smaller integers. Large integers require exact comparisons.
				if (IsLuaNumber(type1) && IsLuaNumber(type2) && IsFloatType(GetTypeCode(promoted))
					&& (IsIntegerType(tc1) || IsIntegerType(tc2)))
				{
					if (tc1 is LuaEmitTypeCode.Int64 or LuaEmitTypeCode.UInt64 || tc2 is LuaEmitTypeCode.Int64 or LuaEmitTypeCode.UInt64)
					{
						var a = Left(EqualityOperandType(tc1));
						var b = Right(EqualityOperandType(tc2));
						if (op is ExpressionType.Equal or ExpressionType.NotEqual)
						{
							var equal = Expression.Call(typeof(LuaEmit), nameof(EqualNumbers), null, a, b);
							return op == ExpressionType.Equal ? equal : Expression.Not(equal);
						}
						if (!floating)
							// Decimal can represent both signed and unsigned 64-bit integers exactly.
							return Expression.MakeBinary(op, Expression.Convert(a, typeof(decimal)), Expression.Convert(b, typeof(decimal)));
						if (tc1 == LuaEmitTypeCode.Int64 && IsFloatType(tc2) || tc2 == LuaEmitTypeCode.Int64 && IsFloatType(tc1))
							return Expression.Call(typeof(LuaEmit), nameof(Ordered), null, a, b, Expression.Constant(op));
					}
					promoted = typeof(double);
				}
			}
			else if (op == ExpressionType.Divide && luaOperand && !floating && type1 != typeof(decimal) && type2 != typeof(decimal))
				promoted = Lua.GetFloatType(lua.NumberType);
			else if (Nullable.GetUnderlyingType(type1) != null || Nullable.GetUnderlyingType(type2) != null)
				promoted = LiftType(type1, tc1, type2, tc2, false);
			else
			{
				promoted = PromoteNumbers(op, type1, type2);
				if (bitwise && floating)
					promoted = LiftIntegerType(promoted);
			}

			var left = Left(promoted);
			var right = Right(shift ? typeof(int) : promoted);
			var floor = (GetTypeCode(promoted) & LuaEmitTypeCode.UnsignedFlag) == 0 && Nullable.GetUnderlyingType(promoted) == null;
			Expression value = op switch
			{
				Lua.IntegerDivide when floor => Expression.Call(typeof(LuaEmit), nameof(LuaFloorDivide), null, left, right),
				Lua.IntegerDivide => Expression.Divide(left, right),
				ExpressionType.Modulo when floor && promoted != typeof(decimal) && (luaOperand || floating && !implicitConversion) => Expression.Call(typeof(LuaEmit), nameof(LuaModulo), null, left, right),
				_ => Expression.MakeBinary(op, left, right)
			};

			if (!comparison && type1.IsEnum && (type1 == type2 || shift))
				return Expression.Convert(value, type1);

			// A genuine CLR long stays a long even when its value would fit into an int.
			if (luaOperand && value.Type == typeof(long) && !floating && type1 != typeof(long) && type2 != typeof(long))
				return ConvertWithRuntime(lua, value, typeof(long), typeof(LuaInteger));
			return value;
		}

		private static Expression BinaryOperationArithmeticExpression(Lua lua, ExpressionType op, Expression expr1, Type type1, Expression expr2, Type type2, Type type1org, Type type2org, LuaMemberAccess access)
		{
			var liftAllowed = true;
			var tc1 = GetTypeCode(type1);
			var tc2 = GetTypeCode(type2);
			var isArithmetic1 = IsNumericOperand(type1);
			var isArithmetic2 = IsNumericOperand(type2);

			if (isArithmetic1 && isArithmetic2)
				return NumericOperation(lua, op, expr1, type1, expr2, type2, access);

			// A declared operator on either operand takes precedence over converting
			// the operands to built-in numbers.
			var operationName = GetOperationMethodName(op);
			if (!String.IsNullOrEmpty(operationName))
			{
				IEnumerable<MethodInfo> Operators(Type type)
					=> LuaType.GetType(type).EnumerateMembers<MethodInfo>(LuaMethodEnumerate.Static, operationName, false, access);

				var members = (type1 == type2 ? Operators(type1) : Operators(type1).Concat(Operators(type2)).Distinct()).ToArray();
				MethodInfo Resolve(Type integerType)
					=> FindMethod(members, new CallInfo(2), null, new[] {
						type1 == typeof(LuaInteger) ? integerType : type1,
						type2 == typeof(LuaInteger) ? integerType : type2
					}, t => t, false);

				Expression Call(MethodInfo method, Expression a, Expression b)
				{
					var parameters = method.GetParameters();
					var first = type1;
					var second = type2;
					return TryConvertWithRuntime(lua, ref a, ref first, parameters[0].ParameterType, access)
						&& TryConvertWithRuntime(lua, ref b, ref second, parameters[1].ParameterType, access)
						? Expression.Call(method, GuardArgument(a, method), GuardArgument(b, method)) : null;
				}

				var method = Resolve(typeof(long));
				if (type1 == typeof(LuaInteger) || type2 == typeof(LuaInteger))
				{
					var small = Resolve(typeof(int));
					if (method != null && small != null && small != method)
					{
						// Overload choice depends on the integer's value. Evaluate each
						// operand once, in source order, before checking the range.
						var a = Expression.Variable(type1);
						var b = Expression.Variable(type2);
						var smallCall = Call(small, a, b);
						var wideCall = Call(method, a, b);
						if (smallCall != null && wideCall != null)
						{
							var fits = IsInt32Argument(type1 == typeof(LuaInteger) ? a : b);
							var resultType = smallCall.Type == wideCall.Type ? smallCall.Type : typeof(object);
							return Expression.Block(new[] { a, b },
								Expression.Assign(a, Lua.EnsureType(expr1, type1)), Expression.Assign(b, Lua.EnsureType(expr2, type2)),
								Expression.Condition(fits, Lua.EnsureType(smallCall, resultType), Lua.EnsureType(wideCall, resultType)));
						}
					}
					method ??= small;
				}
				var rightTable = op == ExpressionType.Multiply && typeof(LuaTable).IsAssignableFrom(type2)
					&& !typeof(LuaTable).IsAssignableFrom(type1);
				if (method != null && !(op is ExpressionType.Equal or ExpressionType.NotEqual && !type1.IsClass && type2.IsClass)
					&& !(rightTable && method.DeclaringType == typeof(LuaTable))
					&& Call(method, expr1, expr2) is Expression call)
					return call;

				// LuaTable's CLR operator requires a table on the left. Try the
				// right metatable before attempting to coerce either operand.
				if (rightTable)
					return Expression.Call(typeof(LuaTable), nameof(LuaTable.Multiply), null,
						Lua.EnsureType(expr1, typeof(object)), Lua.EnsureType(expr2, typeof(object)));
			}

			if (op is not (ExpressionType.Equal or ExpressionType.NotEqual))
			{
				var first = isArithmetic1 ? null : FindImplicitNumber(type1, access);
				var second = isArithmetic2 ? null : FindImplicitNumber(type2, access);
				if ((isArithmetic1 || first != null) && (isArithmetic2 || second != null))
					return NumericOperation(lua, op, expr1, type1, expr2, type2, access, first, second);
			}

			#region -- null compares --

			if (TryBinaryOperationNullCompareExpression(op, expr1, type1, expr2, type2, out var exprNullCompare))
				return exprNullCompare;

			#endregion

			#region -- Is it allowed to convert to an arithmetic type --

			switch (op)
			{
				case ExpressionType.And:
				case ExpressionType.ExclusiveOr:
				case ExpressionType.Or:

				case ExpressionType.LeftShift:
				case ExpressionType.RightShift:

				case ExpressionType.Add:
				case ExpressionType.Subtract:
				case ExpressionType.Multiply:
				case ExpressionType.Divide:
				case Lua.IntegerDivide:
				case ExpressionType.Modulo:
				case ExpressionType.Power:
					if (lua != null && isArithmetic1 && type2 == typeof(string))
					{
						return DynamicExpression.Dynamic(lua.GetBinaryOperationBinder(op), typeof(object),
							Convert(expr1, type1, typeof(object), lua.GetConvertBinder),
							ParseNumberExpression(expr2, type2, typeof(object))
						);
					}
					else if (lua != null && type1 == typeof(string) && isArithmetic2)
					{
						return DynamicExpression.Dynamic(lua.GetBinaryOperationBinder(op), typeof(object),
							ParseNumberExpression(expr1, type1, typeof(object)),
							Convert(expr2, type2, typeof(object), lua.GetConvertBinder)
						);
					}
					else if (lua != null && type1 == typeof(string) && type2 == typeof(string))
					{
						return DynamicExpression.Dynamic(lua.GetBinaryOperationBinder(op), typeof(object),
							ParseNumberExpression(expr1, type1, typeof(object)),
							ParseNumberExpression(expr2, type2, typeof(object))
						);
					}
					break;
			}

			#endregion

			#region -- IComparable interface --

			switch (op)
			{
				case ExpressionType.LessThan:
				case ExpressionType.LessThanOrEqual:
				case ExpressionType.GreaterThan:
				case ExpressionType.GreaterThanOrEqual:
					{
						if (type1 == typeof(string) && type2 == typeof(string))
						{
							var compare = Expression.Call(typeof(LuaString), nameof(LuaString.Compare), null,
								Lua.EnsureType(expr1, typeof(string)), Lua.EnsureType(expr2, typeof(string)));
							return Expression.MakeBinary(op, compare, Expression.Constant(0));
						}

						if ((type1 == typeof(LuaInteger) || type2 == typeof(LuaInteger))
							&& CompareLuaInteger(lua, op, expr1, type1, expr2, type2) is Expression comparison)
							return comparison;

						var isExact = false;
						var compareInterface = GetComparableInterface(type1, type2, ref isExact);
						if (!isExact)
						{
							var isExact2 = false;
							var compareInterface2 = GetComparableInterface(type2, type1, ref isExact2);
							if (isExact2)
							{
								op = ReverseComparison(op);
								return BinaryOperationCompareToExpression(lua, compareInterface2, op, expr2, type2, expr1, type1);
							}
						}
						if (compareInterface != null)
							return BinaryOperationCompareToExpression(lua, compareInterface, op, expr1, type1, expr2, type2);

						// ignore lift for string <-> number converts
						if (tc1 == LuaEmitTypeCode.String && tc2 >= LuaEmitTypeCode.SByte && tc2 <= LuaEmitTypeCode.Double)
							liftAllowed = false;
						else if (tc2 == LuaEmitTypeCode.String && tc1 != LuaEmitTypeCode.Object)
							liftAllowed = false;

					}
					break;
			}

			#endregion

			#region -- IEquatable interface or Object.Equal --

			switch (op)
			{
				case ExpressionType.Equal:
				case ExpressionType.NotEqual:
					{
						var isExact = false;
						var equalableInterface = GetEqualableInterface(type1, type2, ref isExact);
						if (!isExact)
						{
							var isExact2 = false;
							var equalableInterface2 = GetEqualableInterface(type2, type1, ref isExact2);
							if (isExact2)
								return BinaryOperationEqualableToExpression(lua, equalableInterface, op, expr2, type2, expr1, type1);
						}

						if (equalableInterface is not null)
							return BinaryOperationEqualableToExpression(lua, equalableInterface, op, expr1, type1, expr2, type2);
						else
						{
							// exception for char vs string comparisions
							if (type1 == typeof(char) && type2 == typeof(string))
							{
								expr1 = ConvertWithRuntime(lua, expr1, type1, type2, access);
								type1 = type2;
							}
							if (type2 == typeof(string) && type2 == typeof(char))
							{
								expr2 = ConvertWithRuntime(lua, expr2, type2, type1, access);
								type2 = type1;
							}

							expr1 = ConvertWithRuntime(lua, expr1, type1, typeof(object));
							expr2 = ConvertWithRuntime(lua, expr2, type2, typeof(object));

							var expr = Expression.Call(Lua.ObjectEqualsMethodInfo, expr1, expr2);
							return op == ExpressionType.NotEqual ? Expression.Not(expr) : expr;
						}
					}
			}

			#endregion

			#region -- Try to lift type --

			if (liftAllowed && type1 != type2 && !isArithmetic1 && !isArithmetic2)
			{
				if (TryConvertWithRuntime(lua, ref expr1, ref type1, type2, access))
					return BinaryOperationArithmeticExpression(lua, op, expr1, type1, expr2, type2, type1org, type2org, access);
				else if (TryConvertWithRuntime(lua, ref expr2, ref type2, type1, access))
					return BinaryOperationArithmeticExpression(lua, op, expr1, type1, expr2, type2, type1org, type2org, access);
			}

			#endregion

			throw new LuaEmitException(LuaEmitException.OperatorNotDefined, op, type1org.Name, type2org.Name);
		} // func BinaryOperationArithmeticExpression

		private static bool TryBinaryOperationNullCompareExpression(ExpressionType op, Expression expr1, Type type1, Expression expr2, Type type2, out Expression expr)
		{
			if ((op == ExpressionType.Equal || op == ExpressionType.NotEqual)
				&& (expr1 is ConstantExpression c && c.Value is null || expr2 is ConstantExpression c2 && c2.Value is null) // null compare
			)
			{
				expr = Expression.Call(Lua.ObjectReferenceEqualsMethodInfo,
					Convert(expr1, type1, typeof(object), null),
					Convert(expr2, type2, typeof(object), null)
				);
				expr = op == ExpressionType.NotEqual ? Expression.Not(expr) : expr;
				return true;
			}

			expr = null;
			return false;
		} // func TryBinaryOperationNullCompareExpression

		/// <summary>Compares the to types and returns the "higest".</summary>
		/// <param name="type1"></param>
		/// <param name="type2"></param>
		/// <param name="signed"></param>
		/// <returns></returns>
		public static Type LiftType(Type type1, Type type2, bool signed = false)
		{
			if (type1 == type2)
				return type1;

			var tc1 = GetTypeCode(type1);
			var tc2 = GetTypeCode(type2);

			if (IsArithmeticType(tc1) && IsArithmeticType(tc2)) // process only arithmetic types
				return LiftType(type1, tc1, type2, tc2, signed);
			else
				return typeof(object);
		} // func LiftType

		private static Type LiftType(Type type1, LuaEmitTypeCode tc1, Type type2, LuaEmitTypeCode tc2, bool signed)
		{
			// This code depends on the numeric values of TypeCode.

			if (IsFloatType(tc1) && IsFloatType(tc2)) // both are floats
				return tc1 < tc2 ? type2 : type1; // -> use the higest
			else if (IsFloatType(tc1)) // the first one is a float, the other one is a integer
				return type1; // -> use the float
			else if (IsFloatType(tc2)) // the second one is a float, the other one is a integer
				return type2; // -> use the float

			else if ((tc1 & LuaEmitTypeCode.UnsignedFlag) != LuaEmitTypeCode.UnsignedFlag &&
							 (tc2 & LuaEmitTypeCode.UnsignedFlag) != LuaEmitTypeCode.UnsignedFlag) // both types are signed integers
				return tc1 < tc2 ? type2 : type1; // -> use the highest
			else if ((tc1 & LuaEmitTypeCode.UnsignedFlag) != LuaEmitTypeCode.UnsignedFlag) // the first one is signed integer
			{
				if (tc1 > tc2) // the unsigned is lower then the signed
					return type1; // -> use the signed
				else // -> we need a higher signed integer
					return LiftTypeSigned(tc1, tc2);
			}
			else if ((tc2 & LuaEmitTypeCode.UnsignedFlag) != LuaEmitTypeCode.UnsignedFlag)
			{
				if (tc2 > tc1)
					return type2;
				else
					return LiftTypeSigned(tc2, tc1);
			}
			else if (signed) // force unsigned
			{
				if (tc1 > tc2)
					return LiftTypeSigned(tc1, tc2);
				else
					return LiftTypeSigned(tc2, tc1);
			}
			else // both are unsigned
				return tc1 < tc2 ? type2 : type1; // -> use the highest
		} // func LiftType

		private static Type LiftTypeSigned(LuaEmitTypeCode tc1, LuaEmitTypeCode tc2)
		{
			switch (tc2)
			{
				case LuaEmitTypeCode.Byte:
					return typeof(short);
				case LuaEmitTypeCode.UInt16:
					return typeof(int);
				case LuaEmitTypeCode.UInt32:
					return typeof(long);
				case LuaEmitTypeCode.UInt64:
					return typeof(double);
				default:
					throw new InvalidOperationException(String.Format("Internal error in lift type ({0} vs. {1})", tc1, tc2));
			}
		} // func LiftTypeSigned

		private static Type LiftIntegerType(Type type)
			=> type == typeof(LuaInteger) || type == typeof(double) ? typeof(long)
				: type == typeof(float) || type == typeof(char) || GetTypeCode(type) < LuaEmitTypeCode.Int32 ? typeof(int)
				: type;

		#endregion

		#region -- Emit GetMember -----------------------------------------------------

		private static IEnumerable<MemberInfo> GetMemberCandidates(Lua lua, LuaType type, LuaMethodEnumerate search, string name, bool ignoreCase, LuaMemberAccess module)
		{
			// Only the explicitly public static functions of os are part of the Lua API.
			if (search == LuaMethodEnumerate.Static && type.Type == typeof(LuaLibraryOS))
				return type.Type.GetMember(name, MemberTypes.Method, BindingFlags.DeclaredOnly | BindingFlags.Static |
					BindingFlags.Public | (ignoreCase ? BindingFlags.IgnoreCase : 0));

			// Bind Lua argument lists before CLR overload resolution can coerce
			// values or narrow integers. Keep the typed API for CLR callers.
			if (search == LuaMethodEnumerate.Static && type.Type == typeof(LuaLibraryString) &&
				String.Equals(name, nameof(LuaLibraryString.@char), ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
				return new[] { ((Func<object[], string>)LuaLibraryString.LuaChar).Method };

			if (search == LuaMethodEnumerate.Static && type.Type == typeof(LuaLibraryString) &&
				String.Equals(name, nameof(LuaLibraryString.format), ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
				return new[] { ((Func<object[], string>)LuaStringFormat.FromLua).Method };

			var library = search == LuaMethodEnumerate.Static;
			if (type.Type == (library ? typeof(LuaLibraryString) : typeof(string)))
			{
				var handlers = library ? typeof(LuaPatternFunctions) : typeof(LuaPatternFunctions.Methods);
				var flags = BindingFlags.Public | BindingFlags.Static | (ignoreCase ? BindingFlags.IgnoreCase : 0);
				var method = handlers.GetMethod(name, flags);
				if (method != null)
					return new[] { method };
			}

			// Lua entry points preserve original operands and results even through aliases.
			if (library && (type.Type == typeof(LuaTable) || type.Type == typeof(LuaLibraryMath) || type.Type == typeof(LuaLibraryString)))
			{
				var flags = BindingFlags.Public | BindingFlags.Static | (ignoreCase ? BindingFlags.IgnoreCase : 0);
				var handlers = type.Type == typeof(LuaTable) ? typeof(LuaTable.LuaFunctions)
					: type.Type == typeof(LuaLibraryMath) ? typeof(LuaLibraryMath.LuaFunctions) : typeof(LuaPack);
				var method = handlers.GetMethod(name, flags);
				if (method != null)
					return new[] { method };
			}

			return type.EnumerateMembers<MemberInfo>(search, name, ignoreCase, module, lua?.Extensions);
		}

		internal static bool IsReadOnly(Type type, MemberInfo member)
		{
			if (member is not MethodInfo method)
				return false;
			if (method.DeclaringType.IsInterface && type.IsValueType)
			{
				var map = type.GetInterfaceMap(method.DeclaringType);
				var index = Array.IndexOf(map.InterfaceMethods, method.IsGenericMethod ? method.GetGenericMethodDefinition() : method);
				if (index >= 0)
					method = map.TargetMethods[index];
			}
			return method.IsDefined(typeof(IsReadOnlyAttribute), false)
				|| method.DeclaringType.IsDefined(typeof(IsReadOnlyAttribute), false);
		}

		private static string ImmutableError(Type type, MemberInfo member)
			=> $"Cannot use '{member.Name}' on an immutable {type.Name}. Use clone(value) to edit a copy.";

		// Cached call sites see mutable and immutable boxes of the same type.
		// Check the actual receiver each time, before taking its address.
		internal static object CheckReceiver(object target, MemberInfo member, bool getter)
		{
			if (!LuaStruct.IsSnapshot(target) || IsReadOnly(target.GetType(), member))
				return target;
			if (getter)
				return RuntimeHelpers.GetObjectValue(target);
			throw new LuaRuntimeException(ImmutableError(target.GetType(), member), null);
		}

		internal static Expression GetReceiver(Expression target, Type type, MemberInfo member = null, bool getter = false)
		{
			if (target == null)
				return null;
			if (member != null && (LuaStruct.IsStruct(type) || type.IsInterface || type == typeof(ValueType))
				&& !IsReadOnly(type, member))
			{
				if (target.Type.IsValueType)
				{
					// A typed value is a snapshot. Evaluate the receiver exactly once,
					// even on failure, and never give a getter its original address.
					if (!getter)
						return Expression.Block(target, Lua.ThrowExpression(ImmutableError(type, member), type));
					var copy = Expression.Variable(type);
					return Expression.Block(new[] { copy }, Expression.Assign(copy, target), copy);
				}

				target = Expression.Call(typeof(LuaEmit), nameof(CheckReceiver), null,
					target, Expression.Constant(member, typeof(MemberInfo)), Expression.Constant(getter));
			}

			// A conversion would copy a writable box. Unbox keeps its address.
			return target.Type == typeof(object) && type.IsValueType
				? Expression.Unbox(target, type)
				: Lua.EnsureType(target, type);
		}

		private static Expression CaptureReceiver(Expression target)
			=> target == null ? Expression.Default(typeof(object)) : Lua.EnsureType(target, typeof(object));

		// Setter methods can also be called directly or captured as delegates.
		// Check the selected overload even when no property syntax was used.
		internal static bool IsInitOnlySetter(MethodInfo method)
			=> method.IsSpecialName && method.ReturnParameter.GetRequiredCustomModifiers()
				.Any(t => t.FullName == typeof(IsExternalInit).FullName);

		internal static string InitOnlyError(MethodInfo method)
			=> LuaEmitException.GetMessageText(LuaEmitException.CanNotWriteMember, method.DeclaringType.Name, method.Name);

		internal static bool CanWrite(PropertyInfo property, LuaMemberAccess module = null)
			=> LuaMemberAccess.CanAccess(property.SetMethod, module) && !IsInitOnlySetter(property.SetMethod);

		private static readonly CallInfo noArguments = new(0);

		// Select at the call boundary only. An ordinary field, property or table
		// entry holding a LuaResult remains an indexable result list.
		internal static Expression SinglePropertyResult(Expression value, Type returnType)
			=> returnType == typeof(object) || typeof(ILuaValues).IsAssignableFrom(returnType)
				? Expression.Call(typeof(LuaResult), nameof(LuaResult.GetObject), null, Lua.EnsureType(value, typeof(object)))
				: value;

		internal static bool IsPropertyMethod(MethodInfo method)
			=> method.ReturnType != typeof(void) && method.GetParameters().Length == 0
				&& method.IsDefined(typeof(LuaPropertyAttribute), inherit: true);

		// Rank the same visible overloads as an explicit zero-argument call.
		// Never infer a generic method for an implicit read.
		internal static MethodInfo PropertyMethod(MethodInfo[] methods, Type receiver)
		{
			if (!methods.Any(m => !m.ContainsGenericParameters && IsPropertyMethod(m)))
				return null;
			var selected = FindMember(methods, noArguments, Type.EmptyTypes, t => t, receiver != null, receiver);
			return selected != null && IsPropertyMethod(selected) ? selected : null;
		}

		public static LuaTryGetMemberReturn TryGetMember(Expression target, Type targetType, string memberName, bool ignoreCase,
			out Expression result, LuaMemberAccess module = null, LuaMemberRead readMode = LuaMemberRead.Callable, Lua lua = null)
		{
			var luaTargetType = LuaType.GetType(targetType);
			var enumerateType = GetMethodEnumeratorType(target, targetType);

			using (var memberEnum = GetMemberCandidates(lua, luaTargetType, enumerateType, memberName, ignoreCase, module).GetEnumerator())
			{
				if (!memberEnum.MoveNext()) // no member found
				{
					result = null;
					return LuaTryGetMemberReturn.None;
				}

				var methodInfo = memberEnum.Current as MethodInfo; // check for method member
				if (methodInfo != null)
				{
					// Reading s.match returns string.match. Only a colon call supplies s as the subject.
					if (methodInfo.DeclaringType == typeof(LuaPatternFunctions.Methods))
					{
						var function = typeof(LuaPatternFunctions).GetMethod(methodInfo.Name);
						result = Expression.Block(target, Expression.Constant(new LuaMethod(null, function, false, typeof(LuaLibraryString))));
						return LuaTryGetMemberReturn.ValidExpression;
					}

					var overloads = memberEnum.MoveNext()
						? luaTargetType.EnumerateMembers<MethodInfo>(enumerateType, memberName, ignoreCase, module, lua?.Extensions).ToArray() : null;
					if (readMode != LuaMemberRead.Callable)
					{
						var methods = overloads ?? new[] { methodInfo };
						if (readMode is LuaMemberRead.Indexed or LuaMemberRead.IndexedCall && methods.Any(m => m.IsGenericMethodDefinition))
						{
							if (readMode == LuaMemberRead.Indexed && methods.Any(m => m.IsGenericMethodDefinition && IsPropertyMethod(m)))
							{
								result = Expression.Call(typeof(LuaOverloadedMethod), nameof(LuaOverloadedMethod.PropertySelection), null,
									CaptureReceiver(target), Expression.Constant(methods), Expression.Constant(targetType, typeof(Type)));
								return LuaTryGetMemberReturn.ValidExpression;
							}
						}
						else if (PropertyMethod(methods, target == null ? null : targetType) is MethodInfo property)
						{
							result = InvokeMethod(null, property, target, noArguments, Array.Empty<Expression>(),
								e => e, _ => targetType, false, module);
							if (readMode != LuaMemberRead.Value)
								result = SinglePropertyResult(result, property.ReturnType);
							return LuaTryGetMemberReturn.ValidExpression;
						}
					}

					// io and package expose functions backed by per-environment state.
					// CLR method reads evaluate the lookup expression but retain only its type.
					if (target != null && methodInfo.DeclaringType != typeof(LuaFilePackage)
						&& methodInfo.DeclaringType != typeof(LuaLibraryPackage))
					{
						result = Expression.Block(target, LuaMethod.OpenExpression(targetType, methodInfo, overloads));
						return LuaTryGetMemberReturn.ValidExpression;
					}

					if (overloads != null)
					{
						result = Expression.New(Lua.OverloadedMethodConstructorInfo,
							CaptureReceiver(target),
							Expression.Constant(overloads),
							Expression.Constant(false),
							Expression.Constant(methodInfo.DeclaringType != targetType ? targetType : null, typeof(Type))
						);
						return LuaTryGetMemberReturn.ValidExpression;
					}
					else // only one method member -> return the member
					{
						result = Expression.New(Lua.MethodConstructorInfo,
							CaptureReceiver(target),
							Expression.Constant(methodInfo, typeof(MethodInfo)),
							Expression.Constant(false),
							Expression.Constant(methodInfo.DeclaringType != targetType ? targetType : null, typeof(Type))
						);
						return LuaTryGetMemberReturn.ValidExpression;
					}
				}
				else // return a property
				{
					var memberInfo = memberEnum.Current;

					if (memberInfo is FieldInfo)
					{
						result = Expression.MakeMemberAccess(GetReceiver(target, targetType), memberInfo);
						return LuaTryGetMemberReturn.ValidExpression;
					}
					else if (memberInfo is PropertyInfo propertyInfo)
					{
						if (!LuaMemberAccess.CanAccess(propertyInfo.GetMethod, module) || propertyInfo.GetIndexParameters().Length != 0)
						{
							result = null;
							return LuaTryGetMemberReturn.NotReadable;
						}

						result = Expression.MakeMemberAccess(GetReceiver(target, targetType, propertyInfo.GetMethod, getter: true), memberInfo);
						if (propertyInfo.DeclaringType == typeof(LuaLibraryMath) && result.Type == typeof(long))
							result = Convert(result, typeof(long), typeof(LuaInteger), null);
						return LuaTryGetMemberReturn.ValidExpression;
					}
					else if (memberInfo is EventInfo eventInfo)
					{
						result = Expression.New(Lua.EventConstructorInfo,
							CaptureReceiver(target),
							Expression.Constant(eventInfo)
						);
						return LuaTryGetMemberReturn.ValidExpression;
					}
					else if (memberInfo is TypeInfo typeInfo)
					{
						result = Expression.Call(Lua.TypeGetTypeMethodInfoArgType, Expression.Constant(typeInfo.AsType()));
						return LuaTryGetMemberReturn.ValidExpression;
					}
					else
					{
						result = null;
						return LuaTryGetMemberReturn.NotReadable;
					}
				}
			}
		} // func GetMember

		private static LuaMethodEnumerate GetMethodEnumeratorType<TARG>(TARG target, Func<TARG, Expression> getExpr, Func<TARG, Type> getType)
			where TARG : class
			=> target == null ? LuaMethodEnumerate.Static : GetMethodEnumeratorType(getExpr(target), getType(target));

		private static LuaMethodEnumerate GetMethodEnumeratorType(Expression target, Type targetType)
		{
			LuaMethodEnumerate enumerateType;
			if (target == null)
				enumerateType = LuaMethodEnumerate.Static;
			else if (target.Type == targetType)
				enumerateType = LuaMethodEnumerate.Typed;
			else
				enumerateType = LuaMethodEnumerate.Dynamic;
			return enumerateType;
		} // func GetMethodEnumeratorType

		#endregion

		#region -- Emit SetMember -----------------------------------------------------

		public static LuaTrySetMemberReturn TrySetMember(Expression target, Type targetType, string memberName, bool ignoreCase, Func<Type, Expression> set, out Expression result, LuaMemberAccess module = null)
		{
			var luaType = LuaType.GetType(targetType);
			using (var memberEnum = luaType.EnumerateMembers<MemberInfo>(GetMethodEnumeratorType(target, targetType), memberName, ignoreCase, module).GetEnumerator())
			{
				if (!memberEnum.MoveNext())
				{
					result = null;
					return LuaTrySetMemberReturn.None;
				}

				var memberInfo = memberEnum.Current;
				if (memberInfo is PropertyInfo propertyInfo)
				{
					if (!CanWrite(propertyInfo, module) || propertyInfo.GetIndexParameters().Length != 0)
					{
						result = null;
						return LuaTrySetMemberReturn.NotWritable;
					}
					result = Expression.Assign(Expression.Property(GetReceiver(target, targetType, propertyInfo.SetMethod), propertyInfo), GuardArgument(set(propertyInfo.PropertyType), propertyInfo));
					return LuaTrySetMemberReturn.ValidExpression;
				}
				else if (memberInfo is FieldInfo fieldInfo)
				{
					if (fieldInfo.IsInitOnly || fieldInfo.IsLiteral)
					{
						result = null;
						return LuaTrySetMemberReturn.NotWritable;
					}
					result = Expression.Assign(Expression.Field(GetReceiver(target, targetType, fieldInfo), fieldInfo), GuardArgument(set(fieldInfo.FieldType), fieldInfo));
					return LuaTrySetMemberReturn.ValidExpression;
				}
				else if (memberInfo is EventInfo eventInfo)
				{
					result = target == null
						? Expression.Call(eventInfo.AddMethod, set(eventInfo.EventHandlerType))
						: Expression.Call(GetReceiver(target, targetType, eventInfo.AddMethod), eventInfo.AddMethod, set(eventInfo.EventHandlerType));
					return LuaTrySetMemberReturn.ValidExpression;
				}
				else
				{
					result = null;
					return LuaTrySetMemberReturn.NotWritable;
				}
			}
		} // func TrySetMember

		#endregion

		// Constants can be ranked while parsing. For computed integers, reuse
		// the dynamic call site only when the value can change the signature.
		private static bool HasComputedInteger(Expression[] arguments)
			=> arguments.Any(a => a.Type == typeof(LuaInteger) && a is not ConstantExpression)
				&& !arguments.Any(a => a.Type.IsByRefLike);

		// A typed delegate has a fixed signature, but deciding whether its
		// output group can be omitted can still depend on runtime inputs.
		internal static bool NeedsOutputDispatch(MethodInfo invoke, Expression[] arguments)
		{
			if (arguments.Any(a => a.Type.IsByRefLike) || !(HasComputedInteger(arguments) ||
				arguments.Any(a => IsDynamicType(a.Type) || typeof(ILuaValues).IsAssignableFrom(a.Type))))
				return false;
			return OutputCount(invoke.GetParameters()) > 0;
		}

		// Inherited declarations can map to a single implementation or to
		// distinct explicit implementations. Only the runtime receiver knows.
		internal static bool NeedsInterfaceDispatch(Type type, string name)
		{
			if (!type.IsInterface)
				return false;
			var found = false;
			foreach (var parent in type.GetInterfaces())
			{
				if (parent.GetMember(name, MemberTypes.Method, BindingFlags.Instance | BindingFlags.Public |
					BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Length == 0)
					continue;
				if (found)
					return true;
				found = true;
			}
			return false;
		}

		internal static bool NeedsIntegerDispatch(Lua lua, Expression instance, string name, Expression[] arguments)
		{
			if (!HasComputedInteger(arguments) || IsDynamicType(instance.Type) && instance is not ConstantExpression { Value: LuaType })
				return false;
			var type = (instance as ConstantExpression)?.Value as LuaType;
			var members = GetMemberCandidates(lua, type ?? LuaType.GetType(instance.Type),
				type == null ? LuaMethodEnumerate.Typed : LuaMethodEnumerate.Static, name, false, LuaMemberAccess.All);
			using var iterator = members.GetEnumerator();
			return iterator.MoveNext() && (iterator.Current is MethodInfo method &&
				(method.ContainsGenericParameters || OutputCount(method.GetParameters()) > 0) || iterator.MoveNext());
		}

		// Direct type aliases and dynamic LuaType calls must rank the same constructors.
		internal static Expression NewObject<T>(Lua runtime, Type type, CallInfo callInfo, T[] arguments,
			Func<T, Expression> getExpr, Func<T, Type> getType, bool isParse, LuaMemberAccess module)
			where T : class
		{
			if (!LuaMemberAccess.CanAccess(type, module))
				throw new LuaEmitException(LuaEmitException.MemberNotFound, type.Name, "ctor");

			var constructors = type.GetTypeInfo().DeclaredConstructors.Where(c => !c.IsStatic
				&& (c.CallingConvention & CallingConventions.VarArgs) == 0 && LuaMemberAccess.CanAccess(c, module));
			if (!type.IsByRefLike && arguments is Expression[] expressions && HasComputedInteger(expressions) && constructors.Skip(1).Any())
			{
				var args = expressions.Prepend(Expression.Constant(LuaType.GetType(type)));
				return Lua.EnsureType(LuaModuleBinder.Dynamic(module?.Module, runtime.GetInvokeBinder(callInfo), args), type);
			}
			var ci = type.IsValueType && arguments.Length == 0
				? constructors.FirstOrDefault(c => c.GetParameters().Length == 0)
				: FindMember(constructors, callInfo, arguments, getType, false);

			// A zero-initialized view can contain a null managed reference.
			// Only explicit constructors with supplied, by-value inputs are safe.
			if (type.IsByRefLike && (ci == null || ci.GetParameters().Any(p => p.ParameterType.IsByRef
				|| (p.Position >= arguments.Length && !p.IsOptional))))
				return Lua.ThrowExpression($"A scoped view '{type.Name}' requires a matching explicit constructor.", type);

			if (ci == null)
			{
				if (type.IsValueType && arguments.Length == 0)
					return Expression.Default(type);
				throw new LuaEmitException(LuaEmitException.MemberNotFound, type.Name, "ctor");
			}
			return BindParameter(runtime, args => Expression.New(ci, args), ci.GetParameters(),
				callInfo, arguments, getExpr, getType, isParse, module: module);
		}

		#region -- Emit GetIndex, SetIndex --------------------------------------------

		public static Expression GetIndex<TARG>(Lua runtime, TARG instance, TARG[] arguments, Func<TARG, Expression> getExpr, Func<TARG, Type> getType, bool isParse, LuaMemberAccess module)
			where TARG : class
			=> GetIndexAccess(runtime, getExpr(instance), getType(instance), arguments, getExpr, getType, isParse, module);

		public static Expression SetIndex<TARG>(Lua runtime, TARG instance, TARG[] arguments, TARG setTo, Func<TARG, Expression> getExpr, Func<TARG, Type> getType, bool isParse, LuaMemberAccess module)
			where TARG : class
			=> GetIndexAccess(runtime, getExpr(instance), getType(instance), arguments, getExpr, getType, isParse, module, setTo);

		private static Expression GetIndexAccess<TARG>(Lua runtime, Expression instance, Type instanceType, TARG[] arguments, Func<TARG, Expression> getExpr, Func<TARG, Type> getType, bool isParse, LuaMemberAccess module, TARG setTo = null)
			where TARG : class
		{
			var forWrite = setTo != null;

			// The lifetime guard for an implicit span key must surround the entire assignment.
			Expression Access(IndexExpression index)
			{
				if (!forWrite)
					return index;
				var value = ConvertWithRuntime(runtime, getExpr(setTo), getType(setTo), index.Type, module);
				return Expression.Assign(index, GuardArgument(value, index.Indexer));
			}

			if (typeof(Array).GetTypeInfo().IsAssignableFrom(instanceType.GetTypeInfo())) // type is an array
			{
				// create index as integers
				var indexes = new Expression[arguments.Length];
				for (var i = 0; i < indexes.Length; i++)
					indexes[i] = ConvertWithRuntime(runtime, getExpr(arguments[i]), getType(arguments[i]), typeof(int), module);

				return Access(Expression.ArrayAccess(ConvertWithRuntime(runtime, instance, instanceType, instanceType), indexes));
			}
			else // try find a property
			{
				var properties =
					(
						from pi in instanceType.GetRuntimeProperties()
						where (pi.GetMethod ?? pi.SetMethod).IsStatic == (instance == null) && pi.GetIndexParameters().Length > 0
						// Exclude explicit implementations before ranking. Check the
						// selected accessor afterward so a hidden setter cannot redirect a write.
						where LuaMemberAccess.CanAccess(pi, module)
						select pi
					).ToArray();

				var callInfo = new CallInfo(arguments.Length);
				if (properties.Length > 1 && !instanceType.IsByRefLike && arguments is Expression[] expressions && HasComputedInteger(expressions))
				{
					var args = expressions.Prepend(instance);
					return forWrite
						? LuaModuleBinder.Dynamic(module?.Module, runtime.GetSetIndexMember(callInfo), args.Append(getExpr(setTo)))
						: LuaModuleBinder.Dynamic(module?.Module, runtime.GetGetIndexMember(callInfo), args);
				}
				var piIndex = FindMember(properties, callInfo, arguments, getType, false);

				if (piIndex == null)
					throw new LuaEmitException(LuaEmitException.IndexNotFound, instanceType.Name);
				else if (piIndex.PropertyType.IsByRef)
					throw new LuaEmitException(LuaEmitException.ManagedReference, piIndex.Name);
				else if (forWrite ? !CanWrite(piIndex, module) : !LuaMemberAccess.CanAccess(piIndex.GetMethod, module))
					throw new LuaEmitException(forWrite ? LuaEmitException.CanNotWriteMember : LuaEmitException.CanNotReadMember, instanceType.Name, piIndex.Name);
				else
				{
					return BindParameter(runtime,
						  args => Access(Expression.MakeIndex(GetReceiver(instance, instanceType, forWrite ? piIndex.SetMethod : piIndex.GetMethod, getter: !forWrite), piIndex, args)),
						  piIndex.GetIndexParameters(),
						  callInfo,
						  arguments,
						  getExpr, getType, isParse, module: module
					  );
				}
			}
		} // func GetIndexAccess

		#endregion

		#region -- Emit Invoke Member -------------------------------------------------

		#region -- BindParameter ------------------------------------------------------

		// A compiled CLR expression and a Lua function can have the same delegate
		// type and both use DynamicMethod. Remember only Lua-generated methods.
		private static readonly ConditionalWeakTable<MethodInfo, object> luaFunctions = new();

		internal static LuaSource FunctionSource(Delegate function)
			=> luaFunctions.TryGetValue(function.Method, out var value) ? value as LuaSource : null;

		internal static T RegisterLuaFunction<T>(T function, LuaSource source = null) where T : Delegate
		{
			if (source == null)
				luaFunctions.GetOrCreateValue(function.Method);
			else
				luaFunctions.TryAdd(function.Method, source);
			return function;
		}

		private static bool IsLuaTransport(Delegate target)
		{
			if (target == null)
				return false;

			foreach (var entry in Delegate.EnumerateInvocationList(target))
			{
				var method = entry.Method;
				if (method.DeclaringType?.Assembly != typeof(Lua).Assembly && !luaFunctions.TryGetValue(method, out _))
					return false;
			}
			return true;
		}

		private static object BoxIntegerArgument(LuaInteger integer, Delegate target)
			=> IsLuaTransport(target) ? integer : LuaInteger.Compact(integer.Value);

		internal static object CheckObject(object value, Delegate target)
		{
			if (value is LuaInteger integer && !IsLuaTransport(target))
				return LuaInteger.Compact(integer.Value);
			if (LuaStruct.IsSnapshot(value) && !IsLuaTransport(target))
				throw new LuaRuntimeException($"Cannot pass a readonly {value.GetType().Name} as a CLR object. Use clone(value) to supply a writable copy.", 1, true);
			return value;
		}

		private static object[] CheckObjects(object[] values, Delegate target)
		{
			object[] converted = null;
			if (values != null)
				for (var i = 0; i < values.Length; i++)
				{
					var value = CheckObject(values[i], target);
					if (ReferenceEquals(value, values[i]))
						continue;
					// A normal-form argument may be a shared array.
					converted ??= (object[])values.Clone();
					converted[i] = value;
				}
			return converted ?? values;
		}

		// An index key is passed to the accessor. Only the assigned value is stored.
		private static MemberInfo ParameterOwner(ParameterInfo parameter)
			=> parameter.Member is PropertyInfo property ? property.GetMethod ?? property.SetMethod : parameter.Member;

		// Apply the object rule at the selected CLR boundary, never during
		// ordinary Lua conversions. Inspect the completed array after expansion.
		internal static Expression GuardArgument(Expression value, MemberInfo member, Expression target = null, bool packed = false)
		{
			if (value == null || (target == null && member?.DeclaringType?.Assembly == typeof(Lua).Assembly))
				return value;
			var type = value.Type;
			if (type.IsByRefLike && member is FieldInfo or PropertyInfo)
				return Expression.Block(value, Lua.ThrowExpression($"Cannot store a scoped view in '{member.Name}'.", type));
			if (!LuaStruct.CanHoldBox(packed ? type.GetElementType() : type))
				return value;
			if (!packed && value is UnaryExpression { NodeType: ExpressionType.Convert } box && box.Operand.Type == typeof(LuaInteger))
			{
				var integer = Expression.Call(typeof(LuaEmit), nameof(BoxIntegerArgument), null,
					box.Operand, target ?? Expression.Constant(null, typeof(Delegate)));
				return Lua.EnsureType(integer, type);
			}
			var checkedValue = Expression.Call(typeof(LuaEmit), packed ? nameof(CheckObjects) : nameof(CheckObject), null,
				value, target ?? Expression.Constant(null, typeof(Delegate)));
			return Lua.EnsureType(checkedValue, type);
		}

		private static Type ArgumentType(ParameterInfo parameter)
			=> !parameter.ParameterType.IsByRef ? parameter.ParameterType
				: RequiresReference(parameter) ? typeof(LuaReference) : parameter.ParameterType.GetElementType();

		public static Expression BindParameter<T>(Lua lua, Func<Expression[], Expression> emitCall, ParameterInfo[] parameterInfo, CallInfo callInfo, T[] arguments, Func<T, Expression> getExpr, Func<T, Type> getType, bool forParse, Expression delegateTarget = null, LuaMemberAccess module = null, int outputs = 0)
			where T : class
		{
			if (delegateTarget != null && parameterInfo.Length > 0 && PureOut(parameterInfo[^1]))
				FindCall(new[] { (MethodInfo)parameterInfo[^1].Member }, callInfo, arguments, getType, false, null, out outputs);

			var inputs = parameterInfo.Length - outputs;
			// Delegates and previously selected methods can bypass overload resolution.
			for (var i = 0; i < arguments.Length; i++)
				if (arguments[i] is LuaModuleBinder.LocalInput { Annotation: Type annotation } &&
					!MatchesAnnotation(parameterInfo, callInfo, arguments.Length, i, 0, annotation))
					return Lua.ThrowExpression($"No parameter of type '{annotation}' at argument {i + 1}.");
			if (outputs == 0 && !MatchesReferences(parameterInfo, callInfo, arguments, getType))
			{
				if (parameterInfo.Any(p => p.ParameterType.IsByRef && p.ParameterType.GetElementType().IsByRefLike))
					return Lua.ThrowExpression("Cannot pass a scoped view by reference.");
				return Lua.ThrowExpression("Use ref only for writable ref or out parameters, including every output.");
			}

			var views = new Parser.TemporaryViews();

			static bool ReadonlyStruct(ParameterInfo parameter, Type type)
				=> parameter.ParameterType.IsByRef && parameter.IsIn && !parameter.IsOut
					&& LuaStruct.IsStruct(type) && Nullable.GetUnderlyingType(type) == null;

			// A matching in/ref readonly input can alias a writable argument. Keep
			// that box, but still use a temporary for snapshots and conversions.
			Expression ReadonlyBox(Expression value, Type type)
			{
				var box = Expression.Variable(typeof(object), "#input");
				return Expression.Block(new[] { box },
					Expression.Assign(box, value),
					Expression.Condition(Expression.TypeIs(box, type),
						Expression.Call(typeof(LuaStruct), nameof(LuaStruct.CopySnapshot), null, box),
						Expression.Convert(ConvertWithRuntime(lua, box, typeof(object), type, module), typeof(object))));
			}

			Expression BindResult(Expression values, int index, Type type, ParameterInfo parameter)
				=> ReadonlyStruct(parameter, type)
					? ReadonlyBox(GetResultExpression(lua, values, index, typeof(object), parameter, module), type)
					: views.Track(GetResultExpression(lua, values, index, type, parameter, module));

			bool SameElementType(DynamicMetaObject reference, Type parameterType)
			{
				var names = callInfo.ArgumentNames;
				var positional = arguments.Length - names.Count;
				var index = Array.FindIndex(arguments, arg => ReferenceEquals(arg, reference));
				if (index >= positional)
				{
					var name = names[index - positional];
					index = Array.FindIndex(parameterInfo, p => p.Name == name);
				}
				return index >= 0 && index < parameterInfo.Length && parameterInfo[index].ParameterType == parameterType;
			}

			Expression BindArgument(T argument, Type type, ParameterInfo parameter)
			{
				var value = getExpr(argument);
				var source = getType(argument);
				if (argument is DynamicMetaObject { Value: LuaBorrow.Shape shape } && value.Type == typeof(LuaBorrow))
				{
					// Keep an exact in/ref input on the original managed address.
					if (parameter.ParameterType.IsByRef)
					{
						if (parameter.ParameterType.GetElementType() != shape.Type)
							return Lua.ThrowExpression("Incompatible scoped borrow type.", typeof(LuaBorrow));
						if (RequiresReference(parameter) && !shape.Writable)
							return Lua.ThrowExpression("Cannot pass a readonly borrow by writable ref.", typeof(LuaBorrow));
						return value;
					}
					if (!type.IsValueType || type.IsByRefLike)
						return Lua.ThrowExpression(LuaBorrow.Escape, type);
					var read = Expression.Call(typeof(LuaBorrow), nameof(LuaBorrow.Read), new[] { shape.Type }, value);
					return ConvertWithRuntime(lua, read, shape.Type, type, module);
				}
				if (type == typeof(LuaReference))
					return Lua.EnsureType(value, type);
				if (argument is LuaModuleBinder.LocalInput { Reference: not null } alias && parameter.ParameterType.IsByRef &&
					SameElementType(alias.Reference, parameter.ParameterType))
					return Lua.EnsureType(alias.Reference.Expression, typeof(LuaReference));
				if (ReadonlyStruct(parameter, type) && !value.Type.IsValueType
					&& (source == type || source.IsAssignableFrom(type) || typeof(ILuaValues).IsAssignableFrom(source)))
					return ReadonlyBox(ConvertWithRuntime(lua, value, source, typeof(object), module), type);
				// Compact directly into the CLR box. Lua delegates and library
				// functions must still receive the original Lua integer.
				if (source == typeof(LuaInteger) && LuaStruct.CanHoldBox(type) && delegateTarget == null
					&& parameter.Member.DeclaringType?.Assembly != typeof(Lua).Assembly)
				{
					var number = Expression.Field(Lua.EnsureType(value, source), nameof(LuaInteger.Value));
					return Lua.EnsureType(Expression.Call(typeof(LuaInteger), nameof(LuaInteger.Compact), null, number), type);
				}
				// A DLR rule may see a string through an object expression. Cast
				// inside the rule so the span never crosses a dynamic call site.
				if (type == typeof(ReadOnlySpan<char>))
				{
					if (source == typeof(string))
						return views.Track(Expression.Convert(Lua.EnsureType(value, source), type));
					if (source == typeof(object))
						return views.Track(Expression.Call(typeof(LuaEmit), nameof(GetStringSpan), null, value));
					if (typeof(ILuaValues).IsAssignableFrom(source))
						return views.Track(Expression.Call(typeof(LuaEmit), nameof(GetStringSpanArgument), null,
							Lua.EnsureType(value, typeof(ILuaValues)), Expression.Constant(0), Expression.Constant(false)));
				}
				return ConvertWithRuntime(lua, value, source, type, module);
			}

			// Other views require a direct typed argument. A string can supply
			// a ReadOnlySpan<char> in either a named or a positional argument.
			var hasByRef = false;
			for (var i = 0; i < parameterInfo.Length; i++)
			{
				var type = parameterInfo[i].ParameterType;
				if (type.IsByRef)
				{
					if (type.GetElementType().IsByRefLike)
					{
						// Expression.Call can take the address of a typed view directly.
						// Keep it out of reference slots and calls that can return a borrow.
						if (!forParse || delegateTarget != null || RequiresReference(parameterInfo[i])
							|| callInfo.ArgumentNames.Count != 0 || i >= arguments.Length
							|| arguments[i] is not Expression input || input.Type != type.GetElementType()
							|| parameterInfo[i].Member is not MethodInfo method || method.ReturnType.IsByRef
							|| method.ReturnType.IsByRefLike || method.ReturnType.IsPointer || method.ReturnType.IsFunctionPointer)
							return Lua.ThrowExpression("Cannot pass a scoped view by reference.");
						continue;
					}
					if (type.GetElementType().IsPointer || type.GetElementType().IsFunctionPointer ||
						(i < inputs && RequiresReference(parameterInfo[i]) && Nullable.GetUnderlyingType(type.GetElementType()) != null))
						return Lua.ThrowExpression("Unsupported managed reference parameter type.");
					hasByRef = true;
				}
				if (type.IsByRefLike && type != typeof(ReadOnlySpan<char>) &&
					(callInfo.ArgumentNames.Count != 0 || i >= arguments.Length || getType(arguments[i]) != type))
					return Lua.ThrowExpression($"A scoped view '{type.Name}' requires a matching typed argument.");
			}
			for (var i = callInfo.ArgumentNames.Count == 0 ? parameterInfo.Length : 0; i < arguments.Length; i++)
				if (getType(arguments[i]).IsByRefLike)
					return Lua.ThrowExpression("A scoped view requires a matching positional argument list.");

			var argumentExpressions = new Expression[parameterInfo.Length]; // argument-array for the call

			var argumentsWorkedWith = callInfo.ArgumentNames.Count != 0 ? new bool[arguments.Length] : null;
			var positionalArguments = arguments.Length - callInfo.ArgumentNames.Count; // number of positional arguments

			var argumentsIndex = 0; // index of the argument, that is processed
			var lastArgumentStretchCount = 0; // number of LuaResult arguments, processed
			var lastArgumentIsValues = arguments.Length > 0 && argumentsWorkedWith == null && typeof(ILuaValues).IsAssignableFrom(getType(arguments[arguments.Length - 1])); // is last argument a values
			var argumentsCount = lastArgumentIsValues ? positionalArguments - 1 : positionalArguments;

			var parameterIndex = 0; // index of the parameter, that is processed
			var lastParameterIsArray = outputs == 0 && parameterInfo.Length > 0 && argumentsWorkedWith == null && parameterInfo[parameterInfo.Length - 1].ParameterType.IsArray; // is the last argument a array
			var parameterCount = lastParameterIsArray ? parameterInfo.Length - 1 : (argumentsWorkedWith == null ? inputs : Math.Min(positionalArguments, inputs)); // number of "normal" parameters

			ParameterExpression varLuaValues = null;

			#region -- fill all match parameters to arguments, positional --
			while (parameterIndex < parameterCount)
			{
				Expression argumentExpression = null;
				var parameter = parameterInfo[parameterIndex];
				var parameterType = ArgumentType(parameter);

				if (argumentsIndex < argumentsCount) // positional argument exists
				{
					argumentExpression = BindArgument(arguments[argumentsIndex], parameterType, parameter);
					if (argumentsWorkedWith != null)
						argumentsWorkedWith[argumentsIndex] = true;
					argumentsIndex++;
				}
				else if (lastArgumentStretchCount > 0) // stretch LuaResult
				{
					argumentExpression = BindResult(varLuaValues, lastArgumentStretchCount++, parameterType, parameter);
				}
				else if (lastArgumentIsValues) // start stretch of LuaValues
				{
					varLuaValues = Expression.Variable(typeof(ILuaValues), "#values");
					argumentExpression = BindResult(
						Expression.Assign(varLuaValues, ConvertWithRuntime(null, getExpr(arguments[argumentsIndex]), getType(arguments[argumentsIndex]), typeof(ILuaValues))),
						0,
						parameterType,
						parameter
					);

					lastArgumentStretchCount = 1;
					argumentsIndex++; // move of last
				}
				else // No arguments left, if we have a default value, set it or use the default of the type
					argumentExpression = views.Track(GetDefaultParameterExpression(parameter, parameterType));

				if (!ReadonlyStruct(parameter, parameterType))
					argumentExpression = GuardArgument(argumentExpression, ParameterOwner(parameter), delegateTarget);
				argumentExpressions[parameterIndex] = argumentExpression;
				parameterIndex++;
			}
			#endregion

			// fill last argument
			if (argumentsWorkedWith != null)
			{
				#region -- named argument mode --
				parameterCount = inputs;
				while (parameterIndex < parameterCount)
				{
					Expression argumentExpression = null;
					var parameter = parameterInfo[parameterIndex];
					var parameterType = ArgumentType(parameter);

					var nameIndex = callInfo.ArgumentNames.IndexOf(parameter.Name);
					if (nameIndex >= 0) // named argument for the parameter exists
					{
						argumentsIndex = positionalArguments + nameIndex;
						argumentExpression = BindArgument(arguments[argumentsIndex], parameterType, parameter);
						argumentsWorkedWith[argumentsIndex] = true;
					}
					else if (parameter.IsParamArray())
						argumentExpression = Expression.NewArrayInit(parameterType.GetElementType());
					else // set default
					{
						argumentExpression = views.Track(GetDefaultParameterExpression(parameter, parameterType));
					}

					if (!ReadonlyStruct(parameter, parameterType))
						argumentExpression = GuardArgument(argumentExpression, ParameterOwner(parameter), delegateTarget);
					argumentExpressions[parameterIndex] = argumentExpression;
					parameterIndex++;
				}
				#endregion
			}
			else if (lastParameterIsArray) // extent call with the last argument
			{
				#region -- generate vararg for an array --
				Expression argumentExpression;
				var lastParameter = parameterInfo[parameterCount];
				var arrayType = lastParameter.ParameterType.GetElementType();

				if (lastArgumentIsValues && argumentsIndex >= argumentsCount)
				{
					// Collect the remaining results after any fixed arguments, using
					// the same normal/expanded array distinction as direct calls.
					Expression results = varLuaValues;
					if (lastArgumentStretchCount == 0)
					{
						var argument = arguments[argumentsIndex++];
						results = ConvertWithRuntime(null, getExpr(argument), getType(argument), typeof(ILuaValues));
					}
					argumentExpression = Expression.Convert(
						Expression.Call(Lua.GetValuesMethodInfo, results, Expression.Constant(lastArgumentStretchCount),
							Expression.Constant(arrayType), Expression.Constant(!IsLuaArgumentList(lastParameter)), ConversionModule(module)),
						lastParameter.ParameterType);
				}
				else if (argumentsIndex < argumentsCount &&
					arguments[argumentsIndex] is LuaModuleBinder.LocalInput { Annotation: Type declared } &&
					declared == lastParameter.ParameterType)
				{
					// An explicit array denotes the unexpanded form. Never pack a
					// scalar into a new array to satisfy this annotation.
					var argument = arguments[argumentsIndex++];
					if (argumentsIndex != argumentsCount || lastArgumentIsValues ||
						argument is DynamicMetaObject { Value: not null } && !getType(argument).IsArray)
						return Lua.ThrowExpression($"Expected one array of type '{declared}'.");
					argumentExpression = BindArgument(argument, declared, lastParameter);
				}
				else if (argumentsCount - argumentsIndex == 1 && !lastArgumentIsValues &&
					arguments[argumentsIndex] is not LuaModuleBinder.LocalInput { Annotation: not null } && getType(arguments[argumentsIndex]).IsArray
					&& !IsLuaArgumentList(lastParameter)
					&& (!lastParameter.IsParamArray() || lastParameter.ParameterType.IsAssignableFrom(getType(arguments[argumentsIndex]))
						|| !ClrOverload.CanConvert(getType(arguments[argumentsIndex]), arrayType)))
				{
					if (lastParameter.ParameterType.IsAssignableFrom(getType(arguments[argumentsIndex])))
						argumentExpression = Expression.Convert(getExpr(arguments[argumentsIndex]), lastParameter.ParameterType);
					else
					{
						argumentExpression = Expression.Convert(
							Expression.Call(Lua.ConvertArrayMethodInfo,
								Expression.Convert(getExpr(arguments[argumentsIndex]), typeof(Array)),
								Expression.Constant(arrayType), ConversionModule(module)
							),
							lastParameter.ParameterType
						);
					}
					argumentsIndex++;
				}
				else if (argumentsIndex < argumentsCount) // normal arguments left
				{
					var collectedArguments = new List<Expression>();

					// collect all arguments that are left
					for (; argumentsIndex < argumentsCount; argumentsIndex++)
						collectedArguments.Add(BindArgument(arguments[argumentsIndex], arrayType, lastParameter));

					// the last argument is a LuaResult
					if (lastArgumentIsValues)
					{
						// combine the arguments and the last result to the correct array
						var tmpExpr = getExpr(arguments[arguments.Length - 1]);
						var tmpType = getType(arguments[arguments.Length - 1]);
						argumentExpression = Expression.Convert(
							Expression.Call(null, Lua.CombineArrayWithValuesMethodInfo,
								Expression.Convert(Expression.NewArrayInit(arrayType, collectedArguments), typeof(Array)),
								ConvertWithRuntime(lua, tmpExpr, tmpType, typeof(ILuaValues)),
								Expression.Constant(arrayType), ConversionModule(module)
							),
							lastParameter.ParameterType
						);
					}
					else // create a array of the collected arguments
						argumentExpression = Expression.NewArrayInit(arrayType, collectedArguments);
				}
				else // nothing left, create empty array
					argumentExpression = Expression.NewArrayInit(arrayType);

				argumentExpressions[parameterIndex] = GuardArgument(argumentExpression, lastParameter.Member, delegateTarget, packed: true);
				parameterIndex++;
				#endregion
			}

			#region -- emit call block --
			var extras = new List<(int Index, Expression Value)>();
			if (forParse)
			{
				for (var i = argumentsWorkedWith == null ? argumentsIndex : 0; i < arguments.Length; i++)
					if (argumentsWorkedWith == null || !argumentsWorkedWith[i])
						extras.Add((i, getExpr(arguments[i])));
			}

			var exprCall = views.Guard(hasByRef
				? BindByRefCall(parameterInfo, argumentExpressions, inputs, positionalArguments, callInfo.ArgumentNames, extras, emitCall)
				: emitCall(argumentExpressions));
			if (!hasByRef && extras.Count > 0)
			{
				var body = new List<Expression>();
				var result = exprCall.Type == typeof(void) ? null : Expression.Variable(exprCall.Type, "#return");
				body.Add(result == null ? exprCall : Expression.Assign(result, exprCall));
				foreach (var extra in extras)
					body.Add(extra.Value);
				if (result?.Type.IsByRefLike == true)
					Parser.GuardViewSuffix(body, 1);
				if (result != null)
					body.Add(result);
				exprCall = Expression.Block(exprCall.Type, result == null ? Array.Empty<ParameterExpression>() : new[] { result }, body);
			}
			return varLuaValues == null ? exprCall : Expression.Block(new[] { varLuaValues }, exprCall);
			#endregion
		} // func BindParameter

		private static Expression BindByRefCall(ParameterInfo[] parameters, Expression[] arguments, int inputCount, int positional,
			IList<string> names, List<(int Index, Expression Value)> extras, Func<Expression[], Expression> emitCall)
		{
			// Evaluate each input once, in source order, before acquiring any
			// addresses. This includes named arguments and surplus Lua arguments.
			var inputs = new List<ParameterExpression>();
			var body = new List<Expression>();
			var named = new Expression[names.Count];
			var references = new List<(ParameterExpression Slot, Type Element, bool IsOut)>();
			for (var i = inputCount; i < parameters.Length; i++)
			{
				var slot = Expression.Variable(parameters[i].ParameterType.GetElementType(), parameters[i].Name);
				inputs.Add(slot);
				arguments[i] = slot;
			}
			for (var i = 0; i < inputCount; i++)
			{
				var parameter = parameters[i];
				var type = parameter.ParameterType;
				var slot = Expression.Variable(arguments[i].Type, parameter.Name);
				inputs.Add(slot);
				var assign = Expression.Assign(slot, arguments[i]);
				var index = i < positional ? -1 : names.IndexOf(parameter.Name);
				if (index < 0)
					body.Add(assign);
				else
					named[index] = assign;

				if (type.IsByRef && slot.Type == typeof(LuaReference))
				{
					var element = type.GetElementType();
					if (RequiresReference(parameter))
						references.Add((slot, element, parameter.IsOut && !parameter.IsIn));
					arguments[i] = LuaReference.Address(slot, element);
				}
				else if (type.IsByRef && slot.Type == typeof(object) && type.GetElementType().IsValueType)
					arguments[i] = Expression.Unbox(slot, type.GetElementType());
				else
					arguments[i] = slot;
			}
			foreach (var extra in extras)
				if (extra.Index < positional)
					body.Add(extra.Value);
				else
					named[extra.Index - positional] = extra.Value;
			foreach (var assign in named)
				if (assign != null)
					body.Add(assign);

			var invocation = emitCall(arguments);
			// Evaluate a receiver before the inputs. A mutable value receiver
			// needs the address of the original box, not a local copy.
			if (invocation is MethodCallExpression method && method.Object != null)
			{
				var unbox = method.Object as UnaryExpression;
				var target = unbox?.NodeType == ExpressionType.Unbox ? unbox.Operand : method.Object;
				if (!target.Type.IsValueType)
				{
					var receiver = Expression.Variable(target.Type, "#receiver");
					inputs.Add(receiver);
					body.Insert(0, Expression.Assign(receiver, target));
					invocation = method.Update(target == method.Object ? receiver : unbox.Update(receiver), method.Arguments);
				}
			}

			if (references.Count != 0)
			{
				// Enter initialized refs first in case one is also an out destination.
				// Failed setup restores earlier bindings. Once the host starts, even
				// an exception must preserve all writes through the managed addresses.
				var started = Expression.Variable(typeof(bool), "#started");
				inputs.Add(started);
				body.Add(Expression.Assign(started, Expression.Constant(false)));
				invocation = Expression.Block(Expression.Assign(started, Expression.Constant(true)), invocation);
				foreach (var reference in references.OrderBy(r => r.IsOut).Reverse())
				{
					var owner = Expression.Variable(typeof(bool), "#owner");
					var enter = Expression.Call(reference.Slot, nameof(LuaReference.Enter), null,
						Expression.Constant(reference.Element, typeof(Type)), Expression.Constant(reference.IsOut));
					var release = Expression.IfThenElse(started,
						Expression.Call(reference.Slot, nameof(LuaReference.Exit), null, owner),
						Expression.Call(reference.Slot, nameof(LuaReference.Abort), null, owner));
					invocation = Expression.Block(new[] { owner }, Expression.Assign(owner, enter), Expression.TryFinally(invocation, release));
				}
			}
			if (inputCount == arguments.Length)
				body.Add(invocation);
			else
			{
				// Materialize the fresh output locals only after a successful call
				// and reference writeback. Each declared value owns exactly one slot.
				var values = new List<Expression>();
				if (invocation.Type == typeof(void))
					body.Add(invocation);
				else
					values.Add(Lua.EnsureType(invocation, typeof(object)));
				for (var i = inputCount; i < arguments.Length; i++)
					values.Add(Lua.EnsureType(arguments[i], typeof(object)));
				body.Add(Expression.Call(typeof(LuaResult), nameof(LuaResult.FromSlots), null,
					Expression.NewArrayInit(typeof(object), values)));
			}
			return Expression.Block(inputs, body);
		}

		private static Expression GetDefaultParameterExpression(ParameterInfo parameter, Type typeParameter)
		{
			if (typeParameter == typeof(ReadOnlySpan<char>))
				return parameter.IsOptional ? Expression.Default(typeParameter) : Lua.ThrowExpression(StringSpanError, typeParameter);
			return parameter.IsOptional ? Expression.Constant(parameter.DefaultValue, typeParameter) : Expression.Default(typeParameter);
		}

		#endregion

		#region -- FindMember ---------------------------------------------------------

		private static ParameterInfo[] GetMemberParameter<TMEMBERTYPE>(TMEMBERTYPE mi, bool isMemberCall)
		{
			if (mi is MethodBase mb)
			{
				return isMemberCall && mb.IsStatic ?
					mb.GetParameters().Skip(1).ToArray() :
					mb.GetParameters();
			}

			return mi is PropertyInfo pi ? pi.GetIndexParameters() : new ParameterInfo[0];
		} // func GetMemberParameter

		#region -- enum MemberMatchValue ----------------------------------------------

		internal enum MemberMatchValue
		{
			/// <summary>Error no value</summary>
			None = 0,

			/// <summary>No type conversation needed, type matches exact (penalty 0).</summary>
			Exact,
			/// <summary>No type conversation needed, value is assignable (penalty 0).</summary>
			AssignableMatch,
			/// <summary>Generic parameter can used and converted (penalty 1).</summary>
			GenericMatch,
			/// <summary>Numeric simple downgrade exists (e.g. byte to int, penalty 4)</summary>
			NumericImplicitConvert,

			/// <summary>A implicit conversation exists (penalty 2).</summary>
			ImplicitConversion,
			/// <summary>A explicit conversation exists (penalty 7).</summary>
			ExplicitConversion,
			/// <summary>There is a string autoconvert (penalty 10).</summary>
			StringAutoConvert,
			/// <summary>Dynamic conversation possible (penalty 5).</summary>
			DynamicAutoConvert,
			StructBox
		} // enum MemberMatchValue

		internal static int[] memberMatchPenalty = new int[] { -1,
			0, 0, 1, 2,
			2, 7, 10, 5, 2
		};

		#endregion

		#region -- struct MemberMatchInfo ---------------------------------------------

		/// <summary>Holds the result of the member.</summary>
		private sealed class MemberMatchInfo<TMEMBERTYPE>
			where TMEMBERTYPE : MemberInfo
		{
			private readonly bool unboundedArguments; // maximal array of arguments
			private readonly int argumentsLength;     // number of arguments we need to match
			private int matchCount = 0;
			private int matchesOnBeginning = 0;
			private int conversionPenalty = 0;

			private TMEMBERTYPE currentMember;
			internal int currentParameterLength;

			public MemberMatchInfo(bool unboundedArguments, int argumentsLength)
			{
				this.unboundedArguments = unboundedArguments;
				this.argumentsLength = argumentsLength;
			} // ctor

			public void Reset(TMEMBERTYPE member, ParameterInfo[] parameter)
			{
				conversionPenalty = 0;
				matchCount = 0;
				matchesOnBeginning = 0;
				currentMember = member;

				// get the parameter length
				currentParameterLength = parameter.Length > 0 ? (IsParamArray(parameter[parameter.Length - 1]) ? Int32.MaxValue : parameter.Length) : 0;
			} // proc Reset

			public void SetMatch(MemberMatchValue value, int matches = 1, bool markBeginning = false)
			{
				if (conversionPenalty < 0)
					return;

				var penality = memberMatchPenalty[(int)value];
				if (penality < 0) // no match
				{
					conversionPenalty = penality;
				}
				else
				{
					// count start matches
					if (markBeginning || matchCount == matchesOnBeginning)
					{
						if (penality == 0)
							matchesOnBeginning += matches;
					}
					matchCount += matches;

					// count penaltity
					conversionPenalty += penality;
				}
			} // proc SetMatch

			public bool IsBetter(MemberMatchInfo<TMEMBERTYPE> other) // is this better than other
			{
				if (IsFailed)
				{
					if (other.IsFailed // both failed, try match argument counter
						&& currentParameterLength != other.currentParameterLength && argumentsLength == currentParameterLength)
					{
						Debug.WriteLine($" === failed (equal)");
						return true;
					}
					else
						Debug.WriteLine("  === failed");
					return false;
				}

				if (other.IsFailed)
				{
					Debug.WriteLine(" ==> other is IsFailed");
					return true;
				}

				if (IsPerfect)
				{
					Debug.WriteLine("  ==> IsPerfect");
					return true;
				}

				if (other.IsPerfect)
				{
					Debug.WriteLine("  ==> other IsPerfect");
					return true;
				}

				if (other.NonAssigned > NonAssigned)
				{
					Debug.WriteLine($"  ==> none matches {other.NonAssigned} > {NonAssigned}");
					return true;
				}
				else if (other.NonAssigned == NonAssigned)
				{
					if (other.conversionPenalty > conversionPenalty)
					{
						Debug.WriteLine($"  ==> penalty {other.conversionPenalty} > {conversionPenalty}");
						return true;
					}

					if (other.matchesOnBeginning < matchesOnBeginning)
					{
						Debug.WriteLine($"  ==> on beginning {other.matchesOnBeginning} < {matchesOnBeginning}");
						return true;
					}

					if (other.matchCount < matchCount)
					{
						Debug.WriteLine($"  ==> total matches {other.matchCount} < {matchCount}");
						return true;
					}
				}

				Debug.WriteLine($"  === not better");
				return false;
			} // func IsBetter

			public TMEMBERTYPE CurrentMember => currentMember;

			public bool IsPerfect => matchCount == matchesOnBeginning && (currentParameterLength == Int32.MaxValue || argumentsLength == currentParameterLength) && conversionPenalty == 0 && NonAssigned == 0;
			public int NonAssigned => Math.Max(0, (unboundedArguments ? Int32.MaxValue : argumentsLength) - matchCount);
			public bool IsFailed => conversionPenalty < 0;

			public string DebugInfo => $"penalty: {(conversionPenalty < 0 ? "failed" : conversionPenalty)}; assigned: {matchCount} ~{matchesOnBeginning}~ missing: {NonAssigned}";
		} // struct MemberMatchInfo

		#endregion

		#region -- class MemberMatch --------------------------------------------------

		/// <summary>Holds the description of the arguments and the compare algorithm.</summary>
		private sealed class MemberMatch<TMEMBERTYPE, TARG>
			where TMEMBERTYPE : MemberInfo
			where TARG : class
		{
			private readonly CallInfo callInfo;
			private readonly int positionalArguments;
			private readonly TARG[] arguments;
			private readonly bool lastArgumentIsExpandable;
			private readonly Func<TARG, Type> getType;
			private readonly Action<ParameterInfo[], MemberMatchInfo<TMEMBERTYPE>> resetAlgorithm;

			public MemberMatch(CallInfo callInfo, TARG[] arguments, Func<TARG, Type> getType)
			{
				// init reset parameter
				this.callInfo = callInfo;
				this.positionalArguments = arguments.Length - callInfo.ArgumentNames.Count; // number of positional arguments
				this.arguments = arguments;
				this.getType = getType;
				this.lastArgumentIsExpandable = arguments.Length > 0 && typeof(ILuaValues).IsAssignableFrom(getType(arguments[arguments.Length - 1]));

#if DEBUG
				var sbCallSignature = new StringBuilder();
				for (var i = 0; i < arguments.Length; i++)
				{
					if (sbCallSignature.Length > 0)
						sbCallSignature.Append(", ");

					if (i >= positionalArguments)
						sbCallSignature.Append(callInfo.ArgumentNames[i - positionalArguments]).Append(": ");
					sbCallSignature.Append(getType(arguments[i]));
				}
#endif

				// choose the algorithm
				if (arguments.Length == 0 || positionalArguments == arguments.Length)
				{
					if (lastArgumentIsExpandable)
						resetAlgorithm = ResetPositionalMax;
					else
						resetAlgorithm = ResetPositional;
				}
				else
					resetAlgorithm = ResetNamed;

#if DEBUG
				Debug.WriteLine($"Call: {sbCallSignature} -> use {resetAlgorithm.GetMethodInfo().Name}");
#endif
			} // ctor

			public void Reset(TMEMBERTYPE member, TMEMBERTYPE closed, bool isMemberCall, MemberMatchInfo<TMEMBERTYPE> target)
			{
				Debug.WriteLine($"Reset member: {member}");

				var parameterInfo = GetMemberParameter(member, isMemberCall);
				target.Reset(closed, parameterInfo);
				resetAlgorithm(parameterInfo, target);
				Debug.WriteLine($"      Result: {target.DebugInfo}");
			} // proc Reset

			private void ResetPositionalPart(ParameterInfo[] parameterInfos, int length, MemberMatchInfo<TMEMBERTYPE> target)
			{
				for (var i = 0; i < length; i++)
				{
					var parameterInfo = parameterInfos[i];
					if (i >= arguments.Length)
					{
						if (lastArgumentIsExpandable)
							target.SetMatch(MemberMatchValue.DynamicAutoConvert); // dynamic conversation
						else
							break; // default values, no matches
					}
					else
					{
						var argumentType = getType(arguments[i]).GetTypeInfo();
						var memberMatchValue = GetParameterMatch(parameterInfo, argumentType);
						target.SetMatch(memberMatchValue);
					}

					if (target.IsFailed)
						return;
				}
			} // proc ResetPositionalPart

			private void ResetPositional(ParameterInfo[] parameterInfo, MemberMatchInfo<TMEMBERTYPE> target)
			{
				if (target.currentParameterLength == Int32.MaxValue) // arguments
				{
					// check first part
					var length = parameterInfo.Length - 1;
					ResetPositionalPart(parameterInfo, length, target);

					// array to array match
					if (arguments.Length == parameterInfo.Length)
					{
						var argLastType = getType(arguments[arguments.Length - 1]);
						var paramLastInfo = parameterInfo[parameterInfo.Length - 1];
						if (argLastType.IsArray && paramLastInfo.ParameterType.IsArray && !IsLuaArgumentList(paramLastInfo))
						{
							var memberMatchValue = GetParameterMatch(paramLastInfo, argLastType.GetTypeInfo(), parameterIsParamsArray: true);
							target.SetMatch(memberMatchValue, matches: target.currentParameterLength - arguments.Length + 1); // mark all as matched
							return;
						}
					}

					// test the array
					var rest = lastArgumentIsExpandable ? Int32.MaxValue - length : arguments.Length - length;
					var elementType = parameterInfo[parameterInfo.Length - 1].ParameterType.GetElementType();
					if (elementType == typeof(object) && arguments.Skip(length).Any(a => LuaStruct.IsStruct(getType(a))))
						target.SetMatch(MemberMatchValue.StructBox, matches: rest);
					else if (elementType == typeof(object))
						target.SetMatch(MemberMatchValue.Exact, matches: rest);
					else if (rest > 0 && (LuaStruct.IsStruct(elementType) || elementType.IsGenericParameter)
						&& arguments.Skip(length).All(a => elementType == getType(a) || elementType.IsGenericParameter))
						target.SetMatch(MemberMatchValue.GenericMatch, matches: rest);
					else // array needs to expand
						target.SetMatch(MemberMatchValue.DynamicAutoConvert, matches: rest);
				}
				else
					ResetPositionalPart(parameterInfo, parameterInfo.Length, target);
			} // proc ResetPositional

			private void ResetPositionalMax(ParameterInfo[] parameterInfo, MemberMatchInfo<TMEMBERTYPE> target)
			{
				if (parameterInfo.Length == 0)
					return;

				var lastParam = parameterInfo[parameterInfo.Length - 1];
				var lastParamIsArray = IsParamArray(lastParam);

				var length = lastParamIsArray ? parameterInfo.Length - 1 : parameterInfo.Length;
				ResetPositionalPart(parameterInfo, length, target);

				// the last part will match
				if (lastParamIsArray && lastArgumentIsExpandable)
				{
					var memberMatch = GetParameterMatch(lastParam, typeof(object).GetTypeInfo(), true);
					target.SetMatch(memberMatch, matches: Int32.MaxValue - length);
				}
			} // proc ResetPositionalMax

			private void ResetNamed(ParameterInfo[] parameterInfo, MemberMatchInfo<TMEMBERTYPE> target)
			{
				// check the positional part
				ResetPositionalPart(parameterInfo, Math.Min(parameterInfo.Length, positionalArguments), target);

				// check the named
				if (positionalArguments < parameterInfo.Length)
				{
					for (var i = 0; i < callInfo.ArgumentNames.Count; i++)
					{
						var index = Array.FindIndex(parameterInfo, positionalArguments, c => c.Name == callInfo.ArgumentNames[i]);
						if (index != -1)
						{
							target.SetMatch(GetParameterMatch(parameterInfo[index], getType(arguments[positionalArguments + i]).GetTypeInfo()), markBeginning: true);
							if (target.IsFailed)
								return;
						}
					}
				}
			} // proc ResetNamed

			public bool IsLastArgumentIsExpandable => lastArgumentIsExpandable;
		} // class MemberMatch

		#endregion

		internal static bool FitsInt32(LuaInteger integer)
			=> integer.Value is >= int.MinValue and <= int.MaxValue;

		internal static Expression IsInt32Argument(Expression integer)
			=> Expression.Call(typeof(LuaEmit), nameof(FitsInt32), null, Lua.EnsureType(integer, typeof(LuaInteger)));

		// An annotation fixes a parameter type before normal overload ranking.
		// ref/out still require a marker and must share the original storage.
		private static bool MatchesAnnotation(ParameterInfo[] parameters, CallInfo call, int count, int index, int offset, Type annotation)
		{
			// BindParameter prepends extension receivers without changing CallInfo.
			var positional = count - call.ArgumentNames.Count;
			var p = index + offset;
			if (index >= positional)
			{
				var name = call.ArgumentNames[index - positional];
				for (p = offset; p < parameters.Length && parameters[p].Name != name; p++) { }
			}
			else if (p >= parameters.Length && parameters.Length > offset && parameters[^1].IsParamArray())
				p = parameters.Length - 1;

			if (p >= parameters.Length)
				return false;
			var type = parameters[p].ParameterType;
			if (type.IsByRef)
				type = type.GetElementType();
			if (index < positional && parameters[p].IsParamArray())
				return type.GetElementType() == annotation || type == annotation && positional + offset == parameters.Length;
			return type == annotation;
		}

		internal static bool RequiresReference(ParameterInfo parameter)
			=> parameter.ParameterType.IsByRef && (!parameter.IsIn || parameter.IsOut);

		// Pair every writable parameter with exactly one explicit marker, including
		// named arguments. A marker must never fall through into a params array.
		internal static bool MatchesReferences<T>(ParameterInfo[] parameters, CallInfo call, T[] arguments,
			Func<T, Type> getType, int offset = 0, LuaReference[] references = null)
		{
			var names = call.ArgumentNames;
			var positional = arguments.Length - names.Count;
			var matched = 0;
			for (var p = 0; p < parameters.Length; p++)
			{
				if (!RequiresReference(parameters[p]))
					continue;
				var index = p - offset;
				if (index < 0)
					return false;
				if (index >= positional)
				{
					var named = names.IndexOf(parameters[p].Name);
					if (named < 0)
						return false;
					index = positional + named;
				}
				if (getType(arguments[index]) != typeof(LuaReference))
					return false;
				// Lua fallback can convert a value, but it cannot change the
				// storage behind a reference. Check this before either ranking.
				if (references?[index] is LuaReference slot)
				{
					var type = parameters[p].ParameterType.GetElementType();
					if (slot.StorageType != typeof(object) && slot.StorageType != type)
						return false;
					// Out ignores the old value. Only a Lua integer can adapt
					// its width for the duration of a ref call.
					if (!PureOut(parameters[p]) && (slot.IsLuaInteger
						? type.IsEnum || Type.GetTypeCode(type) is < TypeCode.SByte or > TypeCode.UInt64
						: !type.IsAssignableFrom(slot.BindingType)))
						return false;
				}
				matched++;
			}
			foreach (var argument in arguments)
				if (getType(argument) == typeof(LuaReference))
					matched--;
			return matched == 0;
		}

		private static Type IntegerArgumentType(LuaInteger integer)
			=> FitsInt32(integer) ? typeof(int) : typeof(long);

		internal static Type ClrArgumentType(object value)
			=> value is LuaInteger integer ? IntegerArgumentType(integer) : value?.GetType();

		public static MethodInfo FindMethod<TARG>(IEnumerable<MethodInfo> members, CallInfo callInfo, TARG instance, TARG[] arguments, Func<TARG, Type> getType, bool isMemberCall)
			where TARG : class
			=> FindMember(members, callInfo, arguments, getType, isMemberCall, instance == null ? null : getType(instance));

		public static TMEMBERTYPE FindMember<TMEMBERTYPE, TARG>(IEnumerable<TMEMBERTYPE> members, CallInfo callInfo, TARG[] arguments, Func<TARG, Type> getType, bool isMemberCall, Type receiverType = null, LuaReference[] references = null, Type[] annotations = null)
			where TMEMBERTYPE : MemberInfo
			where TARG : class
			=> FindCall(members, callInfo, arguments, getType, isMemberCall, receiverType, out _, references, annotations, allowOutputs: false);

		internal static bool PureOut(ParameterInfo parameter)
			=> parameter.ParameterType.IsByRef && parameter.IsOut && !parameter.IsIn;

		private static int OutputCount(ParameterInfo[] parameters)
		{
			var start = parameters.Length;
			while (start > 0 && PureOut(parameters[start - 1]))
			{
				var element = parameters[--start].ParameterType.GetElementType();
				if (element.IsByRefLike || element.IsPointer || element.IsFunctionPointer)
					return 0;
			}
			return parameters.Length - start;
		}

		// Only invocations can adapt a method. Signature selection, constructors
		// and operator lookup must still see the complete CLR parameter list.
		internal static TMEMBERTYPE FindCall<TMEMBERTYPE, TARG>(IEnumerable<TMEMBERTYPE> members, CallInfo callInfo,
			TARG[] arguments, Func<TARG, Type> getType, bool isMemberCall, Type receiverType, out int outputs,
			LuaReference[] references = null, Type[] annotations = null, bool allowOutputs = true)
			where TMEMBERTYPE : MemberInfo
			where TARG : class
		{
			outputs = 0;
			Type ArgumentType(TARG argument)
				=> argument switch
				{
					null or DynamicMetaObject { HasValue: true, Value: null } => null,
					ConstantExpression { Value: null } literal when literal.Type == typeof(object) => null,
					ConstantExpression { Value: LuaInteger literal } => IntegerArgumentType(literal),
					DynamicMetaObject { Value: LuaInteger integer } => IntegerArgumentType(integer),
					_ => getType(argument)
				};

			for (var i = 0; i < arguments.Length; i++)
			{
				if (arguments[i] is LuaModuleBinder.LocalInput { Annotation: Type annotation })
					(annotations ??= new Type[arguments.Length])[i] = annotation;
				if (arguments[i] is not DynamicMetaObject { Value: LuaReference slot })
					continue;
				references ??= new LuaReference[arguments.Length];
				references[i] = slot;
			}

			// BindParameter expands the final result list. Resolve against those
			// same values, not the ILuaValues container. The DLR rule guards the
			// list's length and element types in GetMethodSignatureRestriction.
			if (callInfo.ArgumentNames.Count == 0 && arguments.Length > 0 &&
				arguments[^1] is DynamicMetaObject { Value: ILuaValues values })
			{
				var types = arguments.Take(arguments.Length - 1).Select(ArgumentType)
					.Concat(LuaResult.RawValues(values).Select(ClrArgumentType)).ToArray();
				if (references != null)
					Array.Resize(ref references, types.Length);
				if (annotations != null)
					Array.Resize(ref annotations, types.Length);
				return FindCall(members, new CallInfo(types.Length), types, t => t ?? typeof(object), isMemberCall, receiverType, out outputs, references, annotations, allowOutputs);
			}

			var match = new MemberMatch<TMEMBERTYPE, TARG>(callInfo, arguments, a => ArgumentType(a) ?? getType(a));
			var typesForCall = match.IsLastArgumentIsExpandable ? null : arguments.Select(ArgumentType).ToArray();
			if (references != null && typesForCall != null)
			{
				for (var i = 0; i < references.Length; i++)
					if (references[i] != null)
						typesForCall[i] = references[i].BindingType;
			}
			if (annotations != null && typesForCall != null)
				for (var i = 0; i < annotations.Length; i++)
					if (annotations[i] != null)
						typesForCall[i] = annotations[i];

			var inferenceTypes = typesForCall;
			var applicable = new List<ClrOverload>();
			List<ClrOverload> adapted = null;
			var candidate = new MemberMatchInfo<TMEMBERTYPE>(match.IsLastArgumentIsExpandable, arguments.Length);
			MemberMatchInfo<TMEMBERTYPE> best = null;
			TMEMBERTYPE modifierMismatch = null;
			foreach (var member in members)
			{
				var closed = member;
				if (member is MethodInfo { ContainsGenericParameters: true } method)
				{
					inferenceTypes ??= arguments.Select(ArgumentType).ToArray();
					closed = CloseMethod(method, callInfo, inferenceTypes, isMemberCall && method.IsStatic ? receiverType : null, references, annotations) as TMEMBERTYPE;
					if (closed == null)
						continue;
				}

				var parameters = GetMemberParameter(closed, false);
				var offset = isMemberCall && closed is MethodInfo { IsStatic: true } ? 1 : 0;
				if (annotations != null)
				{
					var matches = true;
					for (var i = 0; i < annotations.Length; i++)
						if (annotations[i] != null && !MatchesAnnotation(parameters, callInfo, arguments.Length, i, offset, annotations[i]))
						{
							matches = false;
							break;
						}
					if (!matches)
						continue;
				}
				if (!MatchesReferences(parameters, callInfo, arguments, getType, offset, references))
				{
					// Keep an otherwise unresolved method for BindParameter to
					// report a catchable modifier error even on typed receivers.
					if (closed is MethodBase)
						modifierMismatch ??= closed;

					// Strip the entire suffix or none of it. Earlier writable
					// parameters still require matching reference arguments.
					if (!allowOutputs || applicable.Count != 0 || best != null || typesForCall == null || closed is not MethodInfo outputMethod)
						continue;
					var count = OutputCount(parameters);
					if (count == 0 || parameters.Length - count < offset + arguments.Length ||
						outputMethod.ReturnType.IsByRef || outputMethod.ReturnType.IsByRefLike ||
						outputMethod.ReturnType.IsPointer || outputMethod.ReturnType.IsFunctionPointer)
						continue;
					var inputs = parameters[..^count];
					// Keep stack-only operands typed. BindParameter can convert
					// the other inputs individually without boxing the view.
					var scopedCall = arguments is Expression[] expressions &&
						(receiverType?.IsByRefLike == true || expressions.Any(e => e.Type.IsByRefLike));
					if (MatchesReferences(inputs, callInfo, arguments, getType, offset, references) &&
						ClrOverload.TryCreate(member, closed, inputs, callInfo, typesForCall, receiverType, scopedCall) is ClrOverload adaptedCall)
						(adapted ??= new List<ClrOverload>()).Add(adaptedCall);
					continue;
				}
				// Open extension registrations only identify the generic definition.
				// The closed receiver must match even when Lua falls back to coercing arguments.
				if (isMemberCall && receiverType != null && member is MethodInfo { IsStatic: true, IsGenericMethodDefinition: true })
				{
					var receiver = LuaType.ExtensionReceiver(parameters[0]);
					if (!ClrOverload.IsStringSpanConversion(receiverType, receiver) &&
						(!receiver.IsAssignableFrom(receiverType) || receiverType.IsArray && !ClrOverload.CanConvert(receiverType, receiver)))
						continue;
				}

				// Lua entry points own their complete argument list, even when
				// their library also exposes typed overloads to CLR callers.
				if (parameters.Length == 1 && IsLuaArgumentList(parameters[0]))
					return closed;
				if (typesForCall != null && closed is MethodBase or PropertyInfo &&
					ClrOverload.TryCreate(member, closed, parameters, callInfo, typesForCall, receiverType) is ClrOverload overload)
					applicable.Add(overload);

				// Keep the Lua ranking for conversions, missing/extra arguments and
				// result lists only when no CLR signature is applicable.
				if (applicable.Count > 0 || best?.IsPerfect == true)
					continue;
				match.Reset(member, closed, isMemberCall, candidate);
				if (best == null || candidate.IsBetter(best))
				{
					(candidate, best) = (best ?? new MemberMatchInfo<TMEMBERTYPE>(match.IsLastArgumentIsExpandable, arguments.Length), candidate);
				}
			}
			// Resolve ambiguity within the winning group. Neither a failed
			// conversion nor a throwing invocation may trigger a second call.
			if (applicable.Count != 0)
				return (TMEMBERTYPE)ClrOverload.Select(applicable, typesForCall, receiverType);
			// Ordinary Lua binding includes conversions and missing or surplus
			// arguments. Preserve that selection even if conversion later throws.
			if (best != null)
				return best.CurrentMember;
			if (adapted == null)
				return modifierMismatch;
			var selected = (TMEMBERTYPE)ClrOverload.Select(adapted, typesForCall, receiverType);
			outputs = OutputCount(GetMemberParameter(selected, false));
			return selected;
		} // func FindCall

		internal static MethodInfo CloseMethod(MethodInfo method, CallInfo callInfo, Type[] arguments, Type receiverType, LuaReference[] references = null, Type[] annotations = null)
		{
			if (!method.IsGenericMethodDefinition)
				return null;
			var parameters = method.GetParameters();
			var generic = method.GetGenericArguments();
			var inferred = new Type[generic.Length];
			List<Type>[] bounds = null;

			void Infer(Type parameter, Type actual)
			{
				if (parameter.IsByRef)
					parameter = parameter.GetElementType();
				if (actual == null || !parameter.ContainsGenericParameters)
					return;
				for (var i = 0; i < generic.Length; i++)
				{
					var bound = FindGenericParameterType(parameter, generic[i], actual);
					if (bound == null || bound == inferred[i])
						continue;
					if (inferred[i] == null)
						inferred[i] = bound;
					else
					{
						// Only collect alternatives if different arguments disagree.
						bounds ??= new List<Type>[generic.Length];
						var choices = bounds[i] ??= new List<Type> { inferred[i] };
						if (!choices.Contains(bound))
							choices.Add(bound);
					}
				}
			}

			Type InferenceType(ParameterInfo parameter, int index)
			{
				// An out variable contributes its declared type, never its old value.
				if (annotations?[index] == null && parameter.IsOut && !parameter.IsIn && references?[index] is LuaReference slot)
					return slot.StorageType == typeof(object) ? null : slot.StorageType;
				return arguments[index];
			}

			var position = 0;
			if (receiverType != null)
			{
				if (parameters.Length == 0)
					return null;
				Infer(parameters[position++].ParameterType, receiverType);
			}
			var positional = arguments.Length - callInfo.ArgumentNames.Count;
			var pack = parameters.Length > 0 && parameters[^1].IsParamArray();
			var singleArray = positional == parameters.Length - position;
			for (var i = 0; i < positional && position < parameters.Length; i++)
			{
				var type = parameters[position].ParameterType;
				var actual = InferenceType(parameters[position], i);
				if (pack && position == parameters.Length - 1)
				{
					if (singleArray && actual?.IsArray == true && type.GetArrayRank() == actual.GetArrayRank())
						actual = actual.GetElementType();
					type = type.GetElementType();
				}
				else
					position++;
				Infer(type, actual);
			}
			for (var i = 0; i < callInfo.ArgumentNames.Count; i++)
			{
				var index = Array.FindIndex(parameters, position, p => p.Name == callInfo.ArgumentNames[i]);
				if (index >= 0)
					Infer(parameters[index].ParameterType, InferenceType(parameters[index], positional + i));
			}

			for (var i = 0; i < inferred.Length; i++)
			{
				if (bounds?[i] != null)
					inferred[i] = FixType(bounds[i]);
				if (inferred[i] == null)
					return null;
				if (inferred[i].IsByRefLike)
				{
					// Infer a view only for a direct readonly T& input. The CLR still
					// checks the allows ref struct constraint in MakeGenericMethod.
					var type = generic[i];
					if (!parameters.Any(p => p.ParameterType == type.MakeByRefType() && !RequiresReference(p))
						|| parameters.Any(p => p.ParameterType == type))
						return null;
				}
			}
			try
			{
				// Only the fully substituted signature can validate constraints
				// involving other type parameters or the inferred type itself.
				return method.MakeGenericMethod(inferred);
			}
			catch (ArgumentException)
			{
				return null;
			}
		}

		private static Type FindGenericParameterType(Type parameterType, Type genericArgumentType, Type actualArgumentType)
		{
			if (parameterType == genericArgumentType)
				return actualArgumentType;
			if (parameterType.IsArray && actualArgumentType.IsArray && parameterType.GetArrayRank() == actualArgumentType.GetArrayRank())
				return FindGenericParameterType(parameterType.GetElementType(), genericArgumentType, actualArgumentType.GetElementType());
			if (!parameterType.IsConstructedGenericType)
				return null;

			var definition = parameterType.GetGenericTypeDefinition();
			Type match = actualArgumentType;
			while (match != null && (!match.IsConstructedGenericType || match.GetGenericTypeDefinition() != definition))
				match = match.BaseType;

			if (match == null && definition.IsInterface)
			{
				foreach (var candidate in actualArgumentType.GetInterfaces())
				{
					if (!candidate.IsConstructedGenericType || candidate.GetGenericTypeDefinition() != definition)
						continue;
					// Multiple implementations provide no unique type for inference.
					if (match != null)
						return null;
					match = candidate;
				}
			}
			if (match == null)
				return null;

			var parameters = parameterType.GenericTypeArguments;
			var arguments = match.GenericTypeArguments;
			for (var i = 0; i < parameters.Length; i++)
			{
				var inferred = FindGenericParameterType(parameters[i], genericArgumentType, arguments[i]);
				if (inferred != null)
					return inferred;
			}
			return null;
		}

		private static Type FixType(List<Type> bounds)
		{
			// A common type must itself occur among the bounds. Unrelated
			// arguments cannot infer object unless another argument supplies it.
			Type result = null;
			foreach (var candidate in bounds)
			{
				var valid = true;
				foreach (var bound in bounds)
				{
					if (!ClrOverload.CanConvert(bound, candidate))
					{
						valid = false;
						break;
					}
				}
				if (valid)
				{
					if (result != null)
						return null;
					result = candidate;
				}
			}
			return result;
		}

		#endregion

		public static bool TryInvokeMember<TARG>(Lua lua, LuaType targetType, TARG target, CallInfo callInfo, TARG[] arguments, string memberName, bool ignoreCase, Func<TARG, Expression> getExpr, Func<TARG, Type> getType, bool allowDynamic, out Expression result, LuaMemberAccess module = null)
			where TARG : class
		{
			var candidates = GetMemberCandidates(lua, targetType, GetMethodEnumeratorType(target, getExpr, getType), memberName, ignoreCase, module);
			if (targetType.Type.IsInterface && target is DynamicMetaObject receiver)
				candidates = LuaOverloadedMethod.DistinctImplementations(candidates, receiver.LimitType);
			var memberInfo = FindCall(
				candidates,
				callInfo, arguments, getType, target != null, target == null ? null : targetType.Type, out var outputs
			);

			if (memberInfo == null) // no member found
			{
				if (arguments.Any(a => getType(a).IsByRefLike))
				{
					result = Lua.ThrowExpression($"Cannot pass a scoped view to '{memberName}' without a matching typed overload.");
					return true;
				}
				result = null;
				return false;
			}
			else // bind member
			{
				if (memberInfo is MethodInfo mi)
				{
					result = InvokeMethod(lua, mi, target, callInfo, arguments, getExpr, getType, allowDynamic, module, outputs);
					return true;
				}
				else if (memberInfo is PropertyInfo pi)
				{
					if (!LuaMemberAccess.CanAccess(pi.GetMethod, module))
						throw new LuaEmitException(LuaEmitException.CanNotReadMember, targetType.FullName, memberName);
					if (pi.PropertyType.IsByRef)
						throw new LuaEmitException(LuaEmitException.ManagedReference, memberName);

					var instance = target == null ? null : GetReceiver(getExpr(target), getType(target), pi.GetMethod, getter: true);

					var parameterInfo = pi.GetIndexParameters();
					if (parameterInfo != null && parameterInfo.Length > 0)
					{
						result = BindParameter<TARG>(lua,
							convertedArguments => Expression.Property(instance, pi, convertedArguments),
							parameterInfo,
							callInfo,
							arguments,
							getExpr,
							getType,
							allowDynamic, module: module
						);
						return true;
					}
					else
					{
						result = Expression.Property(instance, pi);
						return true;
					}
				}
				else if (memberInfo is FieldInfo fi)
				{
					if (fi.FieldType.IsByRef)
						throw new LuaEmitException(LuaEmitException.ManagedReference, memberName);
					var instance = target == null ? null : GetReceiver(getExpr(target), getType(target));
					result = Expression.Field(instance, fi);
					return true;
				}
				else if (memberInfo is EventInfo ev)
				{
					var instance = CaptureReceiver(target == null ? null : getExpr(target));
					result = Expression.New(Lua.EventConstructorInfo,
						instance,
						Expression.Constant(ev)
					);
					return true;
				}
				else if (memberInfo is TypeInfo ti)
				{
					result = Expression.Call(Lua.TypeGetTypeMethodInfoArgType, Expression.Constant(ti.AsType()));
					return true;
				}
				else
				{
					result = null;
					return false;
				}
			}
		} // func TryInvokeMember

		internal static Expression InvokeMethod<TARG>(Lua lua, MethodInfo methodInfo, TARG target, CallInfo callInfo, TARG[] arguments, Func<TARG, Expression> getExpr, Func<TARG, Type> getType, bool allowDynamic, LuaMemberAccess module, int outputs = 0)
			where TARG : class
		{
			Expression result;
			Func<Expression[], Expression> emitCall;
			if (methodInfo.ReturnType.IsByRef)
				throw new LuaEmitException(LuaEmitException.ManagedReference, methodInfo.Name);
			if (IsInitOnlySetter(methodInfo))
				return Lua.ThrowExpression(InitOnlyError(methodInfo));
			if (methodInfo.ContainsGenericParameters) // saved single method
				methodInfo = FindCall(new[] { methodInfo }, callInfo, arguments, getType, target != null, target == null ? null : getType(target), out outputs)
					?? throw new LuaEmitException(LuaEmitException.MemberNotFound, methodInfo.DeclaringType.Name, methodInfo.Name);
			if (target != null) // member call
			{
				if (getType(target).IsByRefLike && !methodInfo.IsStatic && !methodInfo.DeclaringType.IsByRefLike)
					return Lua.ThrowExpression($"Cannot call '{methodInfo.Name}' through a boxed view.");
				if (methodInfo.IsStatic) // extension method
				{
					arguments = (new TARG[] { target }).Concat(arguments).ToArray();
					emitCall = convertedArguments => Expression.Call(null, methodInfo, convertedArguments);
				}
				else
				{
					var targetExpression = GetReceiver(getExpr(target), getType(target), methodInfo);
					emitCall = convertedArguments => Expression.Call(targetExpression, methodInfo, convertedArguments);
				}
			}
			else if (methodInfo.DeclaringType == typeof(LuaTable.LuaFunctions))
				emitCall = convertedArguments => LuaTable.LuaFunctions.EmitCall(methodInfo, convertedArguments);
			else
			{
				emitCall = convertedArguments => Expression.Call(null, methodInfo, convertedArguments);
			}

			result = BindParameter(lua,
				 emitCall,
				 methodInfo.GetParameters(),
				 callInfo,
				 arguments,
				 getExpr,
				 getType,
				 allowDynamic, module: module, outputs: outputs
			 );
			// A public library method keeps its CLR signature when called by a host.
			// Only the Lua invocation exposes its result as a Lua number.
			if (methodInfo.DeclaringType == typeof(LuaLibraryString) || methodInfo.DeclaringType == typeof(LuaPack)
				|| methodInfo.DeclaringType == typeof(LuaPatternFunctions) || methodInfo.DeclaringType == typeof(LuaPatternFunctions.Methods))
			{
				if (result.Type == typeof(int))
					return ConvertWithRuntime(lua, result, result.Type, typeof(LuaInteger));
				if (result.Type == typeof(LuaResult))
					return Expression.Call(result, nameof(LuaResult.WithLuaIntegers), null);
			}
			return result;
		} // func InvokeMethod

		#endregion

		#region -- Reflection Helper --------------------------------------------------

		private static bool CheckArguments(ParameterInfo[] args, Type[] arguments)
		{
			if (args.Length != arguments.Length)
				return false;
			else
			{
				for (var i = 0; i < args.Length; i++)
				{
					if (args[i].ParameterType != arguments[i])
						return false;
				}
			}
			return true;
		} // func CheckArguments

		private static IEnumerable<T> FilterName<T>(IEnumerable<T> list, string sName, ReflectionFlag flags)
			where T : MemberInfo
		{
			var stringComparison = (flags & ReflectionFlag.IgnoreCase) != 0 ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
			return list.Where(mi => String.Compare(mi.Name, sName, stringComparison) == 0);
		} // func FilterName

		private static IEnumerable<T> FilterNeeded<T>(IEnumerable<T> list, ReflectionFlag flags, ReflectionFlag mask, Func<IEnumerable<T>, ReflectionFlag, IEnumerable<T>> filter)
			where T : MemberInfo
		{
			var test = (flags & mask);
			if (test != 0 && test != mask)
				return filter(list, flags);
			else
				return list;
		} // func FilterNeeded

		private static T GetOneResult<T>(TypeInfo ti, string name, ReflectionFlag flags, IEnumerable<T> list, [CallerMemberName] string caller = null)
		{
			if ((flags & ReflectionFlag.NoException) != 0)
				return list.FirstOrDefault();
			else
			{
				using (var e = list.GetEnumerator())
				{
					if (e.MoveNext()) // first element for return
					{
						var miFind = e.Current;
						if (e.MoveNext())
							throw new ArgumentException(String.Format("{0} for {1}.{2}, is not unique.", caller, ti.Name, name));
						return miFind;
					}
					else
						throw new ArgumentException(String.Format("{0} failed for {1}.{2}.", caller, ti.Name, name));
				}
			}
		} // func GetOneResult

		public static FieldInfo FindDeclaredField(this TypeInfo ti, string sName, ReflectionFlag flags)
		{
			var fields = FilterName(ti.DeclaredFields, sName, flags);

			// Static member?
			fields = FilterNeeded(fields, flags, ReflectionFlag.Instance | ReflectionFlag.Static, (l, f) => (f & ReflectionFlag.Static) != 0 ? l.Where(fi => fi.IsStatic) : l.Where(fi => !fi.IsStatic));
			// Public
			fields = FilterNeeded(fields, flags, ReflectionFlag.Public | ReflectionFlag.NonPublic, (l, f) => (f & ReflectionFlag.Public) != 0 ? l.Where(fi => fi.IsPublic) : l.Where(fi => !fi.IsPublic));

			return GetOneResult(ti, sName, flags, fields);
		} // func FindDeclaredField

		public static PropertyInfo FindDeclaredProperty(this TypeInfo ti, string sName, ReflectionFlag flags, params Type[] arguments)
		{
			var properties = FilterName(ti.DeclaredProperties, sName, flags);

			// Static member?
			properties = FilterNeeded(properties, flags, ReflectionFlag.Instance | ReflectionFlag.Static, (l, f) => (f & ReflectionFlag.Static) != 0 ? l.Where(pi => pi.GetMethod.IsStatic) : l.Where(pi => !pi.GetMethod.IsStatic));
			// Public
			properties = FilterNeeded(properties, flags, ReflectionFlag.Public | ReflectionFlag.NonPublic, (l, f) => (f & ReflectionFlag.Public) != 0 ? l.Where(pi => pi.GetMethod.IsPublic) : l.Where(pi => !pi.GetMethod.IsPublic));

			// Arguments
			if (arguments.Length > 0)
				properties = properties.Where(pi => CheckArguments(pi.GetIndexParameters(), arguments));

			return GetOneResult(ti, sName, flags, properties);
		} // func FindDeclaredProperty

		public static ConstructorInfo FindDeclaredConstructor(this TypeInfo ti, ReflectionFlag flags, params Type[] arguments)
		{
			var constructors = ti.DeclaredConstructors;

			// Public
			constructors = FilterNeeded(constructors, flags, ReflectionFlag.Public | ReflectionFlag.NonPublic, (l, f) => (f & ReflectionFlag.Public) != 0 ? l.Where(ci => ci.IsPublic) : l.Where(ci => !ci.IsPublic));

			// Arguments
			if ((flags & ReflectionFlag.NoArguments) == 0)
				constructors = constructors.Where(ci => CheckArguments(ci.GetParameters(), arguments));

			return GetOneResult(ti, "ctor", flags, constructors);
		} // func FindDeclaredConstructor

		public static MethodInfo FindDeclaredMethod(this TypeInfo ti, string sName, ReflectionFlag flags, params Type[] arguments)
		{
			var methods = FilterName(ti.DeclaredMethods, sName, flags);

			// Static member?
			methods = FilterNeeded(methods, flags, ReflectionFlag.Instance | ReflectionFlag.Static, (l, f) => (f & ReflectionFlag.Static) != 0 ? l.Where(mi => mi.IsStatic) : l.Where(mi => !mi.IsStatic));
			// Public
			methods = FilterNeeded(methods, flags, ReflectionFlag.Public | ReflectionFlag.NonPublic, (l, f) => (f & ReflectionFlag.Public) != 0 ? l.Where(mi => mi.IsPublic) : l.Where(mi => !mi.IsPublic));
			// Arguments
			if ((flags & ReflectionFlag.NoArguments) == 0)
				methods = methods.Where(mi => CheckArguments(mi.GetParameters(), arguments));

			return GetOneResult(ti, sName, flags, methods);
		} // func FindDeclaredMethod

		#endregion
	} // class LuaEmit

	#endregion
}