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
using System.ComponentModel;
using System.Dynamic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Neo.IronLua
{
	#region -- class Lua ----------------------------------------------------------------

	/// <summary>All static methods for the language implementation</summary>
	public partial class Lua
	{
#pragma warning disable IDE1006 // Naming Styles
		internal const ExpressionType IntegerDivide = (ExpressionType)(-100);
		private const string jsonPositiveInfinityValue = "\"+Infinity\"";
		private const string jsonNegativeInfinityValue = "\"-Infinity\"";

		// LuaResult
		internal readonly static MethodInfo ResultFromValueMethodInfo;
		internal readonly static ConstructorInfo ResultConstructorInfoArgN;
		internal readonly static PropertyInfo ResultValuesPropertyInfo;
		internal readonly static PropertyInfo ResultEmptyPropertyInfo;
		// LuaVarArg
		internal readonly static ConstructorInfo VarArgConstructorInfoArgN;
		internal readonly static PropertyInfo VarArgValuesPropertyInfo;
		// ILuaValues
		internal readonly static PropertyInfo ValuesIndexPropertyInfo;
		// LuaException
		internal readonly static ConstructorInfo RuntimeExceptionConstructorInfo;
		// LuaTable
		internal readonly static MethodInfo TableSetValueKeyStringMethodInfo;
		internal readonly static MethodInfo TableGetValueKeyStringMethodInfo;
		internal readonly static MethodInfo TableSetValueKeyIntMethodInfo;
		internal readonly static MethodInfo TableGetValueKeyIntMethodInfo;
		internal readonly static MethodInfo TableSetValueKeyObjectMethodInfo;
		internal readonly static MethodInfo TableGetValueKeyObjectMethodInfo;
		internal readonly static MethodInfo TableSetValueKeyListMethodInfo;
		internal readonly static MethodInfo TableGetValueKeyListMethodInfo;

		internal readonly static MethodInfo TableGetCallMemberMethodInfo;
		internal readonly static MethodInfo TableDefineMethodLightMethodInfo;

		internal readonly static FieldInfo TableEntriesFieldInfo;
		internal readonly static MethodInfo TablePropertyChangedMethodInfo;
		internal readonly static FieldInfo TableEntryValueFieldInfo;

		internal readonly static MethodInfo TableAddMethodInfo;
		internal readonly static MethodInfo TableSubMethodInfo;
		internal readonly static MethodInfo TableMulMethodInfo;
		internal readonly static MethodInfo TableDivMethodInfo;
		internal readonly static MethodInfo TableModMethodInfo;
		internal readonly static MethodInfo TablePowMethodInfo;
		internal readonly static MethodInfo TableUnMinusMethodInfo;
		internal readonly static MethodInfo TableIDivMethodInfo;
		internal readonly static MethodInfo TableBAndMethodInfo;
		internal readonly static MethodInfo TableBOrMethodInfo;
		internal readonly static MethodInfo TableBXOrMethodInfo;
		internal readonly static MethodInfo TableBNotMethodInfo;
		internal readonly static MethodInfo TableShlMethodInfo;
		internal readonly static MethodInfo TableShrMethodInfo;
		internal readonly static MethodInfo TableConcatMethodInfo;
		internal readonly static MethodInfo TableLenMethodInfo;
		internal readonly static MethodInfo TableEqualMethodInfo;
		internal readonly static MethodInfo TableLessThanMethodInfo;
		internal readonly static MethodInfo TableLessEqualMethodInfo;
		internal readonly static MethodInfo TableIndexMethodInfo;
		internal readonly static MethodInfo TableNewIndexMethodInfo;
		internal readonly static MethodInfo TableCallMethodInfo;
		// LuaType
		internal readonly static PropertyInfo TypeClrPropertyInfo;
		internal readonly static MethodInfo TypeGetTypeMethodInfoArgType;
		internal readonly static MethodInfo TypeMakeGenericLuaTypeMethodInfo;
		internal readonly static MethodInfo TypeMakeArrayLuaTypeMethodInfo;
		internal readonly static PropertyInfo TypeTypePropertyInfo;
		internal readonly static PropertyInfo TypeParentPropertyInfo;
		// LuaMethod
		internal readonly static ConstructorInfo MethodConstructorInfo;
		internal readonly static ConstructorInfo OverloadedMethodConstructorInfo;
		internal readonly static MethodInfo OverloadedMethodGetMethodMethodInfo;
		internal readonly static PropertyInfo MethodMethodPropertyInfo;
		internal readonly static PropertyInfo MethodNamePropertyInfo;
		internal readonly static PropertyInfo MethodInstancePropertyInfo;
		internal readonly static PropertyInfo MethodTypePropertyInfo;
		// LuaEvent
		internal readonly static ConstructorInfo EventConstructorInfo;
		internal readonly static PropertyInfo AddMethodInfoPropertyInfo;
		internal readonly static PropertyInfo RemoveMethodInfoPropertyInfo;
		internal readonly static PropertyInfo RaiseMethodInfoPropertyInfo;
		// Lua
		internal readonly static MethodInfo ParseNumberObjectMethodInfo;
		internal readonly static MethodInfo ParseNumberTypedMethodInfo;
		internal readonly static MethodInfo RuntimeLengthMethodInfo;
		internal readonly static MethodInfo ConvertValueMethodInfo;
		internal readonly static MethodInfo GetValuesMethodInfo;
		internal readonly static MethodInfo CombineArrayWithValuesMethodInfo;
		internal readonly static MethodInfo ConvertArrayMethodInfo;
		internal readonly static MethodInfo TableSetObjectsMethod;
		internal readonly static MethodInfo ConcatStringMethodInfo;
		internal readonly static MethodInfo ConvertDelegateMethodInfo;
		internal readonly static MethodInfo InitArray1MethodInfo;
		internal readonly static MethodInfo InitArrayNMethodInfo;
		internal readonly static MethodInfo RtConvertValueDynamicMethodInfo;
		internal readonly static MethodInfo RtConvertToStringMethodInfo;
		// Object
		internal readonly static MethodInfo ObjectEqualsMethodInfo;
		internal readonly static MethodInfo ObjectReferenceEqualsMethodInfo;
		// Enum
		internal readonly static MethodInfo EnumParseMethodInfo;
		// String
		internal readonly static FieldInfo StringEmptyFieldInfo;
		internal readonly static PropertyInfo StringItemPropertyInfo;
		// CultureInvariant
		internal readonly static PropertyInfo CultureInvariantPropertyInfo;
		// List
		internal readonly static PropertyInfo ListItemPropertyInfo;
		internal readonly static PropertyInfo ListCountPropertyInfo;
		// INotifyPropertyChanged
		internal readonly static EventInfo NotifyPropertyChangedEventInfo;
		// IDispose
		internal readonly static MethodInfo DisposeDisposeMethodInfo;
		// IEnumerable
		internal readonly static MethodInfo EnumerableGetEnumeratorMethodInfo;
		// IEnumerator
		internal readonly static MethodInfo EnumeratorMoveNextMethodInfo;
		internal readonly static PropertyInfo EnumeratorCurrentPropertyInfo;
		// MethodInfo
		internal readonly static MethodInfo MethodInfoCreateDelegateMethodInfo;

		internal readonly static Type ClosureType;
		internal readonly static FieldInfo ClosureLocalsFieldInfo;
#pragma warning restore IDE1006 // Naming Styles

		#region -- sctor --------------------------------------------------------------

		static Lua()
		{
			// LuaResult
			var tiLuaResult = typeof(LuaResult).GetTypeInfo();
			ResultFromValueMethodInfo = typeof(LuaResult).GetMethod(nameof(LuaResult.FromValue), BindingFlags.Static | BindingFlags.NonPublic);
			ResultConstructorInfoArgN = tiLuaResult.FindDeclaredConstructor(ReflectionFlag.None, typeof(object[]));
			ResultEmptyPropertyInfo = tiLuaResult.FindDeclaredProperty(nameof(LuaResult.Empty), ReflectionFlag.None);
			ResultValuesPropertyInfo = tiLuaResult.FindDeclaredProperty(nameof(LuaResult.Values), ReflectionFlag.None);

			// LuaVarArg
			var tiLuaVarArg = typeof(LuaVarArg).GetTypeInfo();
			VarArgConstructorInfoArgN = tiLuaVarArg.FindDeclaredConstructor(ReflectionFlag.None, typeof(object[]));
			VarArgValuesPropertyInfo = tiLuaVarArg.FindDeclaredProperty(nameof(LuaVarArg.Values), ReflectionFlag.None);

			// ILuaValues
			var tiLuaValues = typeof(ILuaValues).GetTypeInfo();
			ValuesIndexPropertyInfo = tiLuaValues.FindDeclaredProperty("Item", ReflectionFlag.None);

			// LuaException
			var tiLuaRuntimeException = typeof(LuaRuntimeException).GetTypeInfo();
			RuntimeExceptionConstructorInfo = tiLuaRuntimeException.FindDeclaredConstructor(ReflectionFlag.None, typeof(string), typeof(Exception));

			// LuaTable
			var tiLuaTable = typeof(LuaTable).GetTypeInfo();
			TableSetValueKeyStringMethodInfo = tiLuaTable.FindDeclaredMethod(nameof(LuaTable.SetMemberValue), ReflectionFlag.None, typeof(string), typeof(object), typeof(bool), typeof(bool));
			TableGetValueKeyStringMethodInfo = tiLuaTable.FindDeclaredMethod(nameof(LuaTable.GetMemberValueCore), ReflectionFlag.None, typeof(string), typeof(bool), typeof(bool));
			TableSetValueKeyIntMethodInfo = tiLuaTable.FindDeclaredMethod(nameof(LuaTable.SetArrayValue), ReflectionFlag.None, typeof(int), typeof(object), typeof(bool));
			TableGetValueKeyIntMethodInfo = tiLuaTable.FindDeclaredMethod(nameof(LuaTable.GetArrayValueCore), ReflectionFlag.None, typeof(int), typeof(bool));
			TableSetValueKeyObjectMethodInfo = tiLuaTable.FindDeclaredMethod(nameof(LuaTable.SetValueCore), ReflectionFlag.None, typeof(object), typeof(object), typeof(bool));
			TableGetValueKeyObjectMethodInfo = tiLuaTable.FindDeclaredMethod(nameof(LuaTable.GetValueCore), ReflectionFlag.None, typeof(object), typeof(bool));
			TableSetValueKeyListMethodInfo = tiLuaTable.FindDeclaredMethod(nameof(LuaTable.SetValue), ReflectionFlag.None, typeof(object[]), typeof(object), typeof(bool));
			TableGetValueKeyListMethodInfo = tiLuaTable.FindDeclaredMethod(nameof(LuaTable.GetValueCore), ReflectionFlag.None, typeof(object[]), typeof(bool));

			TableDefineMethodLightMethodInfo = tiLuaTable.FindDeclaredMethod(nameof(LuaTable.DefineMethodLight), ReflectionFlag.None, typeof(string), typeof(Delegate));
			TableGetCallMemberMethodInfo = tiLuaTable.FindDeclaredMethod(nameof(LuaTable.GetCallMember), ReflectionFlag.NoArguments);

			TableEntriesFieldInfo = tiLuaTable.FindDeclaredField("entries", ReflectionFlag.None);
			TablePropertyChangedMethodInfo = tiLuaTable.FindDeclaredMethod("OnPropertyChanged", ReflectionFlag.None, typeof(string));
			TableEntryValueFieldInfo = tiLuaTable.GetDeclaredNestedType("LuaTableEntry").FindDeclaredField("value", ReflectionFlag.None);

			TableAddMethodInfo = tiLuaTable.FindDeclaredMethod("OnAdd", ReflectionFlag.NoArguments);
			TableSubMethodInfo = tiLuaTable.FindDeclaredMethod("OnSub", ReflectionFlag.NoArguments);
			TableMulMethodInfo = tiLuaTable.FindDeclaredMethod("OnMul", ReflectionFlag.NoArguments);
			TableDivMethodInfo = tiLuaTable.FindDeclaredMethod("OnDiv", ReflectionFlag.NoArguments);
			TableModMethodInfo = tiLuaTable.FindDeclaredMethod("OnMod", ReflectionFlag.NoArguments);
			TablePowMethodInfo = tiLuaTable.FindDeclaredMethod("OnPow", ReflectionFlag.NoArguments);
			TableUnMinusMethodInfo = tiLuaTable.FindDeclaredMethod("OnUnMinus", ReflectionFlag.NoArguments);
			TableIDivMethodInfo = tiLuaTable.FindDeclaredMethod("OnIDiv", ReflectionFlag.NoArguments);
			TableBAndMethodInfo = tiLuaTable.FindDeclaredMethod("OnBAnd", ReflectionFlag.NoArguments);
			TableBOrMethodInfo = tiLuaTable.FindDeclaredMethod("OnBOr", ReflectionFlag.NoArguments);
			TableBXOrMethodInfo = tiLuaTable.FindDeclaredMethod("OnBXor", ReflectionFlag.NoArguments);
			TableBNotMethodInfo = tiLuaTable.FindDeclaredMethod("OnBNot", ReflectionFlag.NoArguments);
			TableShlMethodInfo = tiLuaTable.FindDeclaredMethod("OnShl", ReflectionFlag.NoArguments);
			TableShrMethodInfo = tiLuaTable.FindDeclaredMethod("OnShr", ReflectionFlag.NoArguments);
			TableConcatMethodInfo = tiLuaTable.FindDeclaredMethod("OnConcat", ReflectionFlag.NoArguments);
			TableLenMethodInfo = tiLuaTable.FindDeclaredMethod("OnLen", ReflectionFlag.NoArguments);
			TableEqualMethodInfo = tiLuaTable.FindDeclaredMethod("OnEqual", ReflectionFlag.NoArguments);
			TableLessThanMethodInfo = tiLuaTable.FindDeclaredMethod("OnLessThan", ReflectionFlag.NoArguments);
			TableLessEqualMethodInfo = tiLuaTable.FindDeclaredMethod("OnLessEqual", ReflectionFlag.NoArguments);
			TableIndexMethodInfo = tiLuaTable.FindDeclaredMethod("OnIndex", ReflectionFlag.NoArguments);
			TableNewIndexMethodInfo = tiLuaTable.FindDeclaredMethod("OnNewIndex", ReflectionFlag.NoArguments);
			TableCallMethodInfo = tiLuaTable.FindDeclaredMethod("OnCall", ReflectionFlag.NoArguments);

			// LuaType
			var tiLuaType = typeof(LuaType).GetTypeInfo();
			TypeClrPropertyInfo = tiLuaType.FindDeclaredProperty(nameof(LuaType.Clr), ReflectionFlag.None);
			TypeGetTypeMethodInfoArgType = tiLuaType.FindDeclaredMethod(nameof(LuaType.GetType), ReflectionFlag.Static, typeof(Type));
			TypeMakeGenericLuaTypeMethodInfo = tiLuaType.FindDeclaredMethod(nameof(LuaType.MakeGenericLuaType), ReflectionFlag.Instance | ReflectionFlag.Public, typeof(LuaType[]), typeof(bool));
			TypeMakeArrayLuaTypeMethodInfo = tiLuaType.FindDeclaredMethod(nameof(LuaType.MakeArrayLuaType), ReflectionFlag.Instance | ReflectionFlag.Public, typeof(int), typeof(bool));
			TypeTypePropertyInfo = tiLuaType.FindDeclaredProperty(nameof(LuaType.Type), ReflectionFlag.None);
			TypeParentPropertyInfo = tiLuaType.FindDeclaredProperty(nameof(LuaType.Parent), ReflectionFlag.None);

			// LuaMethod
			var tiLuaMethod = typeof(LuaMethod).GetTypeInfo();
			MethodConstructorInfo = tiLuaMethod.FindDeclaredConstructor(ReflectionFlag.None, typeof(object), typeof(MethodInfo), typeof(bool), typeof(Type));
			MethodMethodPropertyInfo = tiLuaMethod.FindDeclaredProperty(nameof(LuaMethod.Method), ReflectionFlag.None);

			// LuaOverloadedMethod
			var tiLuaOverloadedMethod = typeof(LuaOverloadedMethod).GetTypeInfo();
			OverloadedMethodConstructorInfo = tiLuaOverloadedMethod.FindDeclaredConstructor(ReflectionFlag.None, typeof(object), typeof(MethodInfo[]), typeof(bool), typeof(Type));
			OverloadedMethodGetMethodMethodInfo = tiLuaOverloadedMethod.FindDeclaredMethod(nameof(LuaOverloadedMethod.GetMethod), ReflectionFlag.None, typeof(bool), typeof(Type[]));

			// ILuaMethod
			var tiLuaMethodInterface = typeof(ILuaMethod).GetTypeInfo();
			MethodNamePropertyInfo = tiLuaMethodInterface.FindDeclaredProperty(nameof(ILuaMethod.Name), ReflectionFlag.None);
			MethodTypePropertyInfo = tiLuaMethodInterface.FindDeclaredProperty(nameof(ILuaMethod.Type), ReflectionFlag.None);
			MethodInstancePropertyInfo = tiLuaMethodInterface.FindDeclaredProperty(nameof(ILuaMethod.Instance), ReflectionFlag.None);

			// Event
			var tiLuaEvent = typeof(LuaEvent).GetTypeInfo();
			EventConstructorInfo = tiLuaEvent.FindDeclaredConstructor(ReflectionFlag.None, typeof(object), typeof(EventInfo));
			AddMethodInfoPropertyInfo = tiLuaEvent.FindDeclaredProperty(nameof(LuaEvent.AddMethodInfo), ReflectionFlag.None);
			RemoveMethodInfoPropertyInfo = tiLuaEvent.FindDeclaredProperty(nameof(LuaEvent.RemoveMethodInfo), ReflectionFlag.None);
			RaiseMethodInfoPropertyInfo = tiLuaEvent.FindDeclaredProperty(nameof(LuaEvent.RaiseMethodInfo), ReflectionFlag.None);

			// Lua
			var tiLua = typeof(Lua).GetTypeInfo();
			ParseNumberObjectMethodInfo = ((Func<string, object>)ParseArithmeticNumber).Method;
			ParseNumberTypedMethodInfo = tiLua.FindDeclaredMethod(nameof(Lua.RtParseNumber), ReflectionFlag.None, typeof(string), typeof(Type));
			RuntimeLengthMethodInfo = ((Func<object, Assembly, int>)RtLengthCore).Method;
			ConvertValueMethodInfo = tiLua.FindDeclaredMethod(nameof(Lua.RtConvertValue), ReflectionFlag.None, typeof(object), typeof(Type));
			GetValuesMethodInfo = ((Func<ILuaValues, int, Type, bool, Assembly, Array>)RtGetValues).Method;
			CombineArrayWithValuesMethodInfo = ((Func<Array, ILuaValues, Type, Assembly, Array>)RtCombineArrayWithValues).Method;
			ConvertArrayMethodInfo = ((Func<Array, Type, Assembly, Array>)RtConvertArray).Method;
			TableSetObjectsMethod = tiLua.FindDeclaredMethod(nameof(Lua.RtTableSetObjects), ReflectionFlag.None, typeof(LuaTable), typeof(object), typeof(int));
			ConcatStringMethodInfo = tiLua.FindDeclaredMethod(nameof(Lua.RtConcat), ReflectionFlag.None | ReflectionFlag.NoArguments);
			ConvertDelegateMethodInfo = tiLua.FindDeclaredMethod(nameof(Lua.RtConvertDelegate), ReflectionFlag.None | ReflectionFlag.NoArguments);
			InitArray1MethodInfo = ((Func<Type, object, Assembly, object>)RtInitArray).Method;
			InitArrayNMethodInfo = ((Func<Type, object[], Assembly, object>)RtInitArray).Method;
			RtConvertValueDynamicMethodInfo = ((Func<object, Assembly, object>)RtConvertValueDynamic<object>).Method.GetGenericMethodDefinition();
			RtConvertToStringMethodInfo = tiLua.FindDeclaredMethod(nameof(RtConvertToString), ReflectionFlag.Static | ReflectionFlag.Public, typeof(object));

			// Object
			var tiObject = typeof(object).GetTypeInfo();
			ObjectEqualsMethodInfo = typeof(LuaStruct).GetTypeInfo().FindDeclaredMethod(nameof(LuaStruct.ValueEquals), ReflectionFlag.Static, typeof(object), typeof(object));
			ObjectReferenceEqualsMethodInfo = tiObject.FindDeclaredMethod(nameof(Object.ReferenceEquals), ReflectionFlag.Public | ReflectionFlag.Static | ReflectionFlag.NoArguments);

			// Enum
			var tiEnum = typeof(Enum).GetTypeInfo();
			EnumParseMethodInfo = tiEnum.FindDeclaredMethod(nameof(Enum.Parse), ReflectionFlag.Static | ReflectionFlag.Public, typeof(Type), typeof(string));

			// String
			var tiString = typeof(string).GetTypeInfo();
			StringEmptyFieldInfo = tiString.FindDeclaredField(nameof(String.Empty), ReflectionFlag.Public | ReflectionFlag.Static);
			StringItemPropertyInfo = tiString.FindDeclaredProperty("Chars", ReflectionFlag.Public | ReflectionFlag.Instance, typeof(int));

			// CulureInfo
			var tiCultureInfo = typeof(CultureInfo).GetTypeInfo();
			CultureInvariantPropertyInfo = tiCultureInfo.FindDeclaredProperty(nameof(CultureInfo.InvariantCulture), ReflectionFlag.Public | ReflectionFlag.Static);

			// List<object>
			var tiList = typeof(List<object>).GetTypeInfo();
			ListItemPropertyInfo = tiList.FindDeclaredProperty("Item", ReflectionFlag.Public | ReflectionFlag.Instance);
			ListCountPropertyInfo = tiList.FindDeclaredProperty(nameof(List<object>.Count), ReflectionFlag.Public | ReflectionFlag.Instance);

			// INotifyPropertyChanged
			var tiNotifyPropertyChanged = typeof(INotifyPropertyChanged).GetTypeInfo();
			NotifyPropertyChangedEventInfo = tiNotifyPropertyChanged.GetDeclaredEvent(nameof(INotifyPropertyChanged.PropertyChanged));
			if (NotifyPropertyChangedEventInfo == null)
				throw new ArgumentException("@NotifyPropertyChangedEventInfo");

			// Dispose
			var tiDispose = typeof(IDisposable).GetTypeInfo();
			DisposeDisposeMethodInfo = tiDispose.FindDeclaredMethod(nameof(IDisposable.Dispose), ReflectionFlag.None);

			// IEnumerator
			var tiEnumerable = typeof(System.Collections.IEnumerable).GetTypeInfo();
			EnumerableGetEnumeratorMethodInfo = tiEnumerable.FindDeclaredMethod(nameof(System.Collections.IEnumerable.GetEnumerator), ReflectionFlag.None);

			// IEnumerator
			var tiEnumerator = typeof(System.Collections.IEnumerator).GetTypeInfo();
			EnumeratorMoveNextMethodInfo = tiEnumerator.FindDeclaredMethod(nameof(System.Collections.IEnumerator.MoveNext), ReflectionFlag.None);
			EnumeratorCurrentPropertyInfo = tiEnumerator.FindDeclaredProperty(nameof(System.Collections.IEnumerator.Current), ReflectionFlag.None);

			// MethodInfo
			var tiMethodInfo = typeof(MethodInfo).GetTypeInfo();
			MethodInfoCreateDelegateMethodInfo = tiMethodInfo.FindDeclaredMethod(nameof(MethodInfo.CreateDelegate), ReflectionFlag.None, typeof(Type), typeof(object));

			// Closure
			ClosureType = typeof(Expression).Assembly.GetType("System.Runtime.CompilerServices.Closure");
			if (ClosureType != null)
			{
				var tiClosureInfo = ClosureType.GetTypeInfo();
				ClosureLocalsFieldInfo = tiClosureInfo.FindDeclaredField("Locals", ReflectionFlag.Instance);
			}
		} // sctor

		#endregion

		#region -- RtParseNumber ------------------------------------------------------

		internal static object BoxInteger(long value)
			=> new LuaInteger(value);

		// Lua literals and tonumber use signed integers. Keep CLR conversions on
		// RtParseNumber, where unsigned results and fractional bases are allowed.
		internal static object RtParseLuaNumber(string number, bool useDouble, int? numberBase = null)
		{
			if (numberBase < 2 || numberBase > 36)
				throw new ArgumentException("Invalid base");

			var text = number.AsSpan().Trim();
			if (text.IsEmpty)
				return null;
			var negative = text[0] == '-';
			var digits = negative || text[0] == '+' ? text[1..] : text;

			if (!numberBase.HasValue)
			{
				if (digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
				{
					digits = digits[2..];
					if (digits.ContainsAny('.', 'p', 'P'))
						return RtParseNumber(number, useDouble, false, keepFloat: true);
					numberBase = 16;
				}
				else
				{
					if (digits.IsEmpty)
						return null;
					if (digits.ContainsAnyExceptInRange('0', '9'))
					{
						// Parse decimal fractions once, with correct rounding even after %.99f.
						// Restrict the alphabet first: TryParse also accepts NaN, infinity and trailing NULs.
						if (digits.ContainsAnyExcept("0123456789.eE+-".AsSpan()))
							return null;
						const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
						if (useDouble)
							return double.TryParse(text, style, CultureInfo.InvariantCulture, out var d) ? d : null;
						return float.TryParse(text, style, CultureInfo.InvariantCulture, out var f) ? f : null;
					}

					// Only implicit decimal integers fall back to floating point on overflow.
					if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
						return BoxInteger(value);
					if (useDouble)
						return double.Parse(text, CultureInfo.InvariantCulture);
					return float.Parse(text, CultureInfo.InvariantCulture);
				}
			}

			// Hexadecimal integers and explicit bases accumulate modulo 2^64.
			if (digits.IsEmpty)
				return null;
			long result = 0;
			foreach (var c in digits)
			{
				var digit = GetDigit(c);
				if (digit < 0 || digit >= numberBase.Value)
					return null;
				result = unchecked(result * numberBase.Value + digit);
			}
			return BoxInteger(negative ? unchecked(-result) : result);
		}

		/// <summary>This function convert numbers, that are automatically convert from strings.</summary>
		internal static object RtParseNumber(string number, bool useDouble)
			=> RtParseNumber(number, useDouble, true);

		internal static object RtParseNumber(string number, bool useDouble, bool throwException, bool keepFloat = false)
		{
			if (number == null || number.Length == 0)
				return ThrowFormatExpression(throwException, "nil", 10);

			// skip spaces
			var offset = SkipSpaces(number, 0);
			if (offset == number.Length)
				return ThrowFormatExpression(throwException, "nil", 10);

			// test for sign
			bool? isNegative = null;
			if (number[offset] == '+')
			{
				offset++;
				isNegative = false;
			}
			else if (number[offset] == '-')
			{
				offset++;
				isNegative = true;
			}

			// test for base
			var numberBase = 10;
			if (offset == number.Length)
				return null;
			else if (number[offset] == '0')
			{
				offset++;
				if (offset == number.Length)
					return 0;
				else
				{
					var c = number[offset];
					if (c == 'x' || c == 'X')
					{
						numberBase = 16;
						isNegative = isNegative ?? false;
						offset++;
					}
					else if (c == 'b' || c == 'B')
					{
						numberBase = 2;
						isNegative = isNegative ?? false;
						offset++;
					}
					else if (c == 'o' || c == 'O')
					{
						numberBase = 8;
						isNegative = isNegative ?? false;
						offset++;
					}
					else
						offset--;
				}
			}

			return RtParseNumber(isNegative, number, offset, numberBase, useDouble, throwException, keepFloat);
		} // proc RtParseNumber

		private static object ParseArithmeticNumber(string number)
			=> RtParseLuaNumber(number, true) ?? RtParseNumber(number);

		internal static object RtParseNumber(string number)
			=> RtParseNumber(number, true, true);

		internal static object RtParseNumber(string number, Type toType)
		{
			var r = RtParseNumber(number);
			if (toType != typeof(object))
				r = Convert.ChangeType(r, toType);
			return r;
		} // func RtParseNumber

		private static int GetDigit(char c)
		{
			if (c >= '0' && c <= '9')
				return c - '0';
			else if (c >= 'A' && c <= 'Z')
				return c - 'A' + 10;
			else if (c >= 'a' && c <= 'z')
				return c - 'a' + 10;
			else
				return -1;
		} // func GetDigit

		private static int SkipSpaces(string number, int offset)
		{
			while (offset < number.Length && Char.IsWhiteSpace(number[offset]))
				offset++;
			return offset;
		} // func SkipSpaces

		internal static object RtParseNumber(bool? isNegative, string number, int offset, int numberBase, bool useDouble, bool throwException, bool keepFloat = false)
		{
			if (numberBase < 2 || numberBase > 36)
				throw new ArgumentException("Invalid base");

			bool isNeg;
			var isNegE = false;

			var border = UInt64.MaxValue / (ulong)numberBase;
			var fraction = 0uL;
			var expBorder = Int32.MaxValue / 10;
			var exponent = 0;
			var scale = 0;

			if (isNegative.HasValue)
				isNeg = isNegative.Value;
			else
			{
				// skip white spaces
				offset = SkipSpaces(number, offset);

				// check sign
				if (offset >= number.Length)
					return ThrowFormatExpression(throwException, number, numberBase);
				else if (number[offset] == '+')
				{
					isNeg = false;
					offset++;
				}
				else if (number[offset] == '-')
				{
					isNeg = true;
					offset++;
				}
				else
					isNeg = false;
			}

			// read the numbers
			var state = 0;
			int n;
			var isNumberReaded = false;
			var isExponentReaded = false;
			while (offset < number.Length)
			{
				// convert the char
				var c = number[offset];

				switch (state)
				{
					case 0: // integer part
					case 2: // integer overflow
						if (c == '.')
						{
							state++; // enter the fractional part, retaining overflow
							break;
						}
						goto case 1;
					case 1: // fractional part
					case 3: // fractional overflow
						if ((c == 'e' || c == 'E') && numberBase == 10) // goto read exponent
							state = 4;
						else if ((c == 'p' || c == 'P') && (numberBase == 2 || numberBase == 8 || numberBase == 16)) // goto read binary exponent
							state = 5;
						else if (Char.IsWhiteSpace(c)) // goto read trailing whitespaces
							state |= 0x100;
						else
						{
							n = GetDigit(c);
							if (n == -1 || n >= numberBase)
								return ThrowFormatExpression(throwException, number, numberBase);

							if (fraction > border)
							{
								// Keep validating digits, but only discarded integer digits change the scale.
								if (state < 2)
									state += 2;
								if (state == 2)
									scale++;
							}
							else
							{
								isNumberReaded |= true;
								fraction = unchecked(fraction * (ulong)numberBase + (ulong)n);
								if (state == 1)
									scale--;
							}
						}
						break;
					case 4: // exponent +/-
					case 5: // bexponent +/-
						if (c == '+')
						{
							isNegE = false;
							state += 2;
						}
						else if (c == '-')
						{
							isNegE = true;
							state += 2;
						}
						else
						{
							state += 2;
							offset--;
						}
						break;
					case 6: // exponent
					case 7: // b exponent
						if (Char.IsWhiteSpace(c)) // goto read trailing whitespaces
							state |= 0x100;
						else
						{
							n = GetDigit(c);
							if (n == -1 || n >= 10 || exponent > expBorder)
								return ThrowFormatExpression(throwException, number, numberBase);

							isExponentReaded |= true;
							exponent = unchecked(exponent * 10 + n);
						}
						break;
					default:
						if ((state & 0x100) != 0) // read trailing spaces
						{
							if (Char.IsWhiteSpace(c))
								break;
							return ThrowFormatExpression(throwException, number, numberBase);
						}
						else
							throw new InvalidOperationException();
				}
				offset++;
			}

			// check for a value
			if (!isNumberReaded)
				return ThrowFormatExpression(throwException, number, numberBase);

			// correct state
			state &= 0xFF;

			// return the value
			if (state == 0) // a integer value
			{
				unchecked
				{
					if (isNeg)
					{
						if (fraction < Int32.MaxValue)
							return -(int)fraction;
						else if (fraction < Int64.MaxValue)
							return -(long)fraction;
						else
							return useDouble ? -(double)fraction : -(float)fraction;
					}
					else
					{
						if (fraction <= Int32.MaxValue)
							return (int)fraction;
						else if (fraction <= UInt32.MaxValue)
							return (uint)fraction;
						else if (fraction <= Int64.MaxValue)
							return (long)fraction;
						else
							return fraction;
					}
				}
			}
			else
			{
				// check for a exponent
				if (state >= 4 && !isExponentReaded)
					return ThrowFormatExpression(throwException, number, numberBase);

				var bias = 1.0;
				if (state == 7)
				{
					if (numberBase == 2)
					{
						bias = 1;
						numberBase = 2;
					}
					else if (numberBase == 8)
					{
						bias = 2;
						numberBase = 2;
					}
					else if (numberBase == 16)
					{
						bias = 4;
						numberBase = 2;
					}
				}

				var t = isNegE ? scale * bias - exponent : scale * bias + exponent;
				var r = fraction * Math.Pow(numberBase, t);
				if (isNeg)
					r = -r;

				if (!keepFloat && state == 7 && (r % 1) == 0)
				{
					if (r >= 0)
					{
						if (r < Int32.MaxValue)
							return (int)r;
						else if (r < UInt32.MaxValue)
							return (uint)r;
						else if (r < Int64.MaxValue)
							return (long)r;
						else if (r < UInt64.MaxValue)
							return (ulong)r;
					}
					else if (r < 0)
					{
						if (r > Int32.MinValue)
							return (int)r;
						else if (r < Int64.MinValue)
							return (long)r;
					}
				}
				return useDouble ? r : (float)r;
			}
		} // func RtParseNumber

		private static object ThrowFormatExpression(bool throwException, string number, int nbase)
		{
			if (throwException)
			{
				string type;
				switch (nbase)
				{
					case 2:
						type = "bin";
						break;
					case 8:
						type = "oct";
						break;
					case 10:
						type = "dec";
						break;
					case 16:
						type = "hex";
						break;
					default:
						type = "base" + nbase.ToString();
						break;
				}
				throw new FormatException(String.Format(Properties.Resources.rsFormatError, number, type));
			}
			else
				return null;
		} // func ThrowFormatExpression

		#endregion

		#region -- RtWriteValue, RtReadValue ------------------------------------------

		internal static void RtWriteValue(TextWriter tw, object value, bool prettyFormatted, int currentLevel, string indent)
		{
			void WriteNumber(string num)
			{
				if (num.IndexOfAny(new char[] { '.', 'e', 'E' }) == -1)
				{
					tw.Write(num);
					tw.Write(".0");
				}
				else
					tw.Write(num);
			} // proc WriteNumber

			var type = value.GetType();
			var typeCode = LuaEmit.GetTypeCode(type);
			switch (typeCode)
			{
				case LuaEmitTypeCode.Boolean:
					tw.Write((bool)value ? "true" : "false");
					break;
				case LuaEmitTypeCode.String:
					{
						var s = (string)value;
						tw.Write("\"");
						for (var i = 0; i < s.Length; i++)
						{
							switch (s[i])
							{
								case '\0':
									tw.Write("\\x00");
									break;
								case '\\':
									tw.Write("\\\\");
									break;
								case '"':
									tw.Write("\\\"");
									break;
								case '\n':
									tw.Write("\\n");
									break;
								case '\r':
									tw.Write("\\r");
									break;
								case '\t':
									tw.Write("\\t");
									break;
								default:
									tw.Write(s[i]);
									break;
							}
						}
						tw.Write("\"");
					}
					break;
				case LuaEmitTypeCode.Char:
					value = value.ToString();
					goto case LuaEmitTypeCode.String;

				case LuaEmitTypeCode.Byte:
				case LuaEmitTypeCode.SByte:
				case LuaEmitTypeCode.Int16:
				case LuaEmitTypeCode.UInt16:
				case LuaEmitTypeCode.Int32:
				case LuaEmitTypeCode.UInt32:
				case LuaEmitTypeCode.Int64:
				case LuaEmitTypeCode.UInt64:
					tw.Write(value);
					break;

				case LuaEmitTypeCode.Single:
					{
						// if you run return tonumber(tostring(0/0)) in c-lua it will return nil
						var n = (float)value;
						if (Single.IsNaN(n))
							tw.Write("nil");
						else if (Single.IsPositiveInfinity(n))
							tw.Write(jsonPositiveInfinityValue);
						else if (Single.IsNegativeInfinity(n))
							tw.Write(jsonNegativeInfinityValue);
						else
							WriteNumber(n.ToString(CultureInfo.InvariantCulture));
					}
					break;
				case LuaEmitTypeCode.Double:
					{
						var n = (double)value;
						if (Double.IsNaN(n))
							tw.Write("nil");
						else if (Double.IsPositiveInfinity(n))
							tw.Write(jsonPositiveInfinityValue);
						else if (Double.IsNegativeInfinity(n))
							tw.Write(jsonNegativeInfinityValue);
						else
							WriteNumber(n.ToString(CultureInfo.InvariantCulture));
					}
					break;
				case LuaEmitTypeCode.Decimal:
					WriteNumber(((decimal)value).ToString(CultureInfo.InvariantCulture));
					break;

				case LuaEmitTypeCode.DateTime:
					value = ((DateTime)value).ToString("o"); // ISO8601
					goto case LuaEmitTypeCode.String;

				case LuaEmitTypeCode.Object:
					if (type == typeof(LuaTable))
					{
						LuaTable.ToLsonCore((LuaTable)value, tw, prettyFormatted, indent, currentLevel);
						break;
					}
					else if (type == typeof(Guid))
					{
						value = ((Guid)value).ToString("B");
						goto case LuaEmitTypeCode.String;
					}
					else if (type == typeof(char[]))
					{
						value = new string((char[])value);
						goto case LuaEmitTypeCode.String;
					}
					else if (type == typeof(DateTimeOffset))
					{
						value = ((DateTimeOffset)value).ToString("o"); // ISO8601
						goto case LuaEmitTypeCode.String;
					}
					else
						goto default;
				default:
					throw new ArgumentException(String.Format(Properties.Resources.rsTypeIsNotSupported, type.Name));
			}
		} // proc RtWriteValue

		/// <summary>Write a lua value in a textwriter</summary>
		/// <param name="tw"></param>
		/// <param name="value"></param>
		/// <param name="prettyFormatted"></param>
		public static void RtWriteValue(TextWriter tw, object value, bool prettyFormatted = true)
			=> RtWriteValue(tw, value, prettyFormatted, 0, "    ");

		/// <summary>Write a lua value in a textwriter</summary>
		/// <param name="value"></param>
		/// <param name="prettyFormatted"></param>
		public static string RtFormatValue(object value, bool prettyFormatted = true)
		{
			using (var tw = new StringWriter())
			{
				RtWriteValue(tw, value, prettyFormatted, 0, "    ");
				return tw.GetStringBuilder().ToString();
			}
		} // func RtFormatValue

		/// <summary>Read a lua value from a token stream.</summary>
		/// <param name="lex">LuaLexer</param>
		/// <returns></returns>
		public static object RtReadValue(ILuaLexer lex)
		{
			object ParserNumber(Token t, bool neg)
				=> RtParseNumber(neg, t.Value, 0, 10, true, true);

			// in this mode we only except one token
			switch (lex.Current.Typ)
			{
				case LuaToken.KwNil:
					lex.Next();
					return null;
				case LuaToken.KwTrue:
					lex.Next();
					return true;
				case LuaToken.KwFalse:
					lex.Next();
					return false;
				case LuaToken.String:
					return Parser.FetchToken(LuaToken.String, lex).Value;
				case LuaToken.Minus:
					lex.Next();
					return ParserNumber(Parser.FetchToken(LuaToken.Number, lex), true);
				case LuaToken.Number:
					return ParserNumber(Parser.FetchToken(LuaToken.Number, lex), false);
				case LuaToken.BracketCurlyOpen:
					return LuaTable.FromLson(lex);
				default:
					throw Parser.ParseError(lex.Current, String.Format(Properties.Resources.rsParseUnexpectedToken, LuaLexer.GetTokenName(lex.Current.Typ), "string|number"));
			}
		} // func RtReadValue

		/// <summary>Read a lua value from a text reader.</summary>
		/// <param name="tr"></param>
		/// <returns></returns>
		public static object RtReadValue(TextReader tr)
		{
			using (var lex = LuaLexer.Create("value.lua", tr))
			{
				lex.Next();
				return RtReadValue(lex);
			}
		} // proc RtReadValue

		/// <summary>Read a lua value from a string.</summary>
		/// <param name="value"></param>
		/// <returns></returns>
		public static object RtReadValue(string value)
		{
			using (var tr = new StringReader(value))
				return RtReadValue(tr);
		} // func RtReadValue

		#endregion

		#region -- RtConvertValue, RtConvertDelegate ----------------------------------

		/// <summary></summary>
		/// <typeparam name="T"></typeparam>
		/// <param name="value"></param>
		/// <returns></returns>
		public static object RtConvertValueDynamic<T>(object value)
			=> RtConvertValueDynamic<T>(value, null);

		private static object RtConvertValueDynamic<T>(object value, Assembly module)
		{
			var c = CallSite<Func<CallSite, object, T>>.Create(new LuaConvertBinder(null, typeof(T), module));
			return c.Target(c, value);
		} // func RtConvertValueDynamic

		/// <summary>Converts the value to the type, like NeoLua will do it.</summary>
		/// <param name="value">value, that should be converted.</param>
		/// <param name="toType">type to which the value should be converted.</param>
		/// <returns>converted value</returns>
		public static object RtConvertValue(object value, Type toType)
		{
			var result = RtConvertValue(value, toType, null);
			return toType == typeof(object) ? LuaInteger.ToClr(result) : result;
		}

		internal static object RtConvertValue(object value, Type toType, Assembly module)
		{
			if (value == null)
			{
				if (toType == typeof(string))
					return String.Empty;
				else if (toType == typeof(bool))
					return false;
				else if (toType.GetTypeInfo().IsValueType)
					return Activator.CreateInstance(toType);
				else
					return null;
			}
			else
			{
				var fromType = value.GetType();
				if (fromType == toType)
					return value;
				else if (toType == typeof(LuaInteger))
					return new LuaInteger(Convert.ToInt64(value, CultureInfo.InvariantCulture));
				else if (fromType == typeof(LuaResult))
					return RtConvertValue(((LuaResult)value).Raw(0), toType, module);
				else if (toType == typeof(LuaResult))
					return LuaResult.FromValue(value);
				else if (toType == typeof(object))
					return value;
				else if (toType == typeof(string))
				{
					if (fromType == typeof(bool))
						return  RtConvertBoolToString((bool)value);
					else
					{
						if (value == null)
							return null;
						else
						{
							var convertToString = LuaEmit.GetTypeCode(fromType) != LuaEmitTypeCode.Object ? null : LuaEmit.FindConvertOperator(fromType, typeof(string), module);
							if (convertToString != null)
								return RtConvertValue(convertToString.Invoke(null, new object[] { value }), toType, module);
							else
								return RtConvertToString(value);
						}
					}
				}
				else
				{
					var typeinfoTo = toType.GetTypeInfo();
					var typeinfoFrom = fromType.GetTypeInfo();

					if (typeinfoTo.BaseType == typeof(MulticastDelegate) && typeinfoTo.BaseType == typeinfoFrom.BaseType)
						return RtConvertDelegate(toType, (Delegate)value);
					else if (toType.IsArray && fromType.IsArray)
						return RtConvertArray((Array)value, toType.GetElementType(), module);
					else
					{
						var tcFrom = LuaEmit.GetTypeCode(fromType);
						var tcTo = LuaEmit.GetTypeCode(toType);
						if (tcTo == LuaEmitTypeCode.Object)
						{
							if (typeinfoTo.IsAssignableFrom(typeinfoFrom))
								return value;
							else
							{
								var methodInfo = RtConvertValueDynamicMethodInfo.MakeGenericMethod(toType);
								return methodInfo.Invoke(null, new object[] { value, module });
							}
						}
						else
						{
							// convert from string to number through lua parser
							if (tcFrom == LuaEmitTypeCode.String && tcTo >= LuaEmitTypeCode.SByte && tcTo <= LuaEmitTypeCode.Decimal)
							{
								if (typeinfoTo.IsEnum)
									value = Enum.Parse(toType, (string)value);
								else
									value = Lua.RtParseNumber((string)value, true);
							}

							// convert to correct type
							switch (tcTo)
							{
								case LuaEmitTypeCode.Boolean:
									value = value != null;
									break;
								case LuaEmitTypeCode.Char:
									value = Convert.ToChar(value, CultureInfo.InvariantCulture);
									break;
								case LuaEmitTypeCode.DateTime:
									value = Convert.ToDateTime(value, CultureInfo.InvariantCulture);
									break;
								case LuaEmitTypeCode.String:
									value = Convert.ToString(value, CultureInfo.InvariantCulture);
									break;

								case LuaEmitTypeCode.SByte:
									value = Convert.ToSByte(value, CultureInfo.InvariantCulture);
									break;
								case LuaEmitTypeCode.Int16:
									value = Convert.ToInt16(value, CultureInfo.InvariantCulture);
									break;
								case LuaEmitTypeCode.Int32:
									value = Convert.ToInt32(value, CultureInfo.InvariantCulture);
									break;
								case LuaEmitTypeCode.Int64:
									value = Convert.ToInt64(value, CultureInfo.InvariantCulture);
									break;
								case LuaEmitTypeCode.Byte:
									value = Convert.ToByte(value, CultureInfo.InvariantCulture);
									break;
								case LuaEmitTypeCode.UInt16:
									value = Convert.ToUInt16(value, CultureInfo.InvariantCulture);
									break;
								case LuaEmitTypeCode.UInt32:
									value = Convert.ToUInt32(value, CultureInfo.InvariantCulture);
									break;
								case LuaEmitTypeCode.UInt64:
									value = Convert.ToUInt64(value, CultureInfo.InvariantCulture);
									break;
								case LuaEmitTypeCode.Single:
									value = Convert.ToSingle(value, CultureInfo.InvariantCulture);
									break;
								case LuaEmitTypeCode.Double:
									value = Convert.ToDouble(value, CultureInfo.InvariantCulture);
									break;
								case LuaEmitTypeCode.Decimal:
									value = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
									break;

								default:
									throw new InvalidOperationException("TypeCode unknown");
							}

							// check for generic and enum
							if (typeinfoTo.IsGenericType && toType.GetGenericTypeDefinition() == typeof(Nullable<>))
								return Activator.CreateInstance(toType, value);
							else if (typeinfoTo.IsEnum)
								return Enum.ToObject(toType, value);
							else
								return value;
						}
					}
				}
			}
		} // func RtConvertValue

		internal static Delegate RtConvertDelegate(Type toType, Delegate dlg)
		{
			try
			{
				// A Lua function always has a result list. CLR callbacks returning
				// void discard that list after the call, including an empty one.
				var signature = toType.GetMethod("Invoke");
				var source = dlg.GetType().GetMethod("Invoke");
				if (signature?.ReturnType == typeof(void) && source?.ReturnType == typeof(LuaResult)
					&& source.GetParameters().Select(p => p.ParameterType).SequenceEqual(signature.GetParameters().Select(p => p.ParameterType)))
				{
					var parameters = signature.GetParameters().Select(p => Expression.Parameter(p.ParameterType)).ToArray();
					return Expression.Lambda(toType, Expression.Invoke(Expression.Constant(dlg), parameters), parameters).Compile();
				}
				var delegateMethodInfo = dlg.GetMethodInfo();
				if (delegateMethodInfo.GetType().Name == "RuntimeMethodInfo") // runtime method -> use create delegate
				{
					return delegateMethodInfo.CreateDelegate(toType, dlg.Target);
				}
				else // dynamic method -> create the delegate from the DynamicMethod.Invoke
				{
					var mi = dlg.GetType().GetTypeInfo().GetDeclaredMethod("Invoke");
					return mi.CreateDelegate(toType, dlg);
				}
			}
			catch (Exception e)
			{
				throw new LuaRuntimeException(String.Format(Properties.Resources.rsBindConversionNotDefined, dlg.GetType().Name, toType.Name), e);
			}
		} // func RtConvertDelegate

		private static string RtConvertBoolToString(bool value)
			=> value ? "true" : "false";

		/// <summary>Convert object to string (fixed).</summary>
		/// <param name="value"></param>
		/// <returns></returns>
		public static string RtConvertToString(object value)
		{
			value = LuaStruct.CopySnapshot(value);
			if (value == null)
				return null;
			else if (value is bool b)
				return RtConvertBoolToString(b);
			else if (value is IConvertible c)
				return c.ToString(CultureInfo.InvariantCulture);
			else if (value is IFormattable f)
				return f.ToString(null, CultureInfo.InvariantCulture);
			else
				return value.ToString();
		} // func RtConvertToString

		#endregion

		#region -- RtGetResultValues, RtCombineArrayWithResult, RtConvertArray --------

		/// <summary>Get the part of the result as an array. If there are not enough values in the array, it returns a empty array.</summary>
		/// <param name="v"></param>
		/// <param name="startAt"></param>
		/// <param name="typeElementType">Type of the elements of the result array.</param>
		/// <param name="allowArray">A single matching CLR array can supply the parameter in normal form.</param>
		/// <param name="module">Calling module for element conversions.</param>
		/// <returns></returns>
		internal static Array RtGetValues(ILuaValues v, int startAt, Type typeElementType, bool allowArray, Assembly module)
		{
			var values = LuaResult.RawValues(v);
			var length = values.Length - startAt;
			if (allowArray && length == 1 && values[startAt] is Array array &&
				ClrOverload.CanConvert(array.GetType(), typeElementType.MakeArrayType()))
				return array;
			if (length > 0)
			{
				var r = Array.CreateInstance(typeElementType, length);
				for (var i = 0; i < length; i++)
					r.SetValue(RtConvertValue(values[i + startAt], typeElementType, module), i);
				return r;
			}
			else
				return Array.CreateInstance(typeElementType, 0); // empty array
		} // func GetValues

		/// <summary>Combines a array with the result.</summary>
		/// <param name="args"></param>
		/// <param name="v"></param>
		/// <param name="typeArray"></param>
		/// <param name="module">Calling module for element conversions.</param>
		/// <returns></returns>
		internal static Array RtCombineArrayWithValues(Array args, ILuaValues v, Type typeArray, Assembly module)
		{
			var values = LuaResult.RawValues(v);
			var argsLength = args.Length;
			var valuesLength = values.Length;

			var r = Array.CreateInstance(typeArray, argsLength + valuesLength);

			// copy args
			for (var i = 0; i < argsLength; i++)
				r.SetValue(args.GetValue(i), i);

			// add the result
			for (var i = 0; i < valuesLength; i++)
				r.SetValue(RtConvertValue(values[i], typeArray, module), argsLength + i);

			return r;
		} // func CombineArrayWithValues

		internal static Array RtConvertArray(Array src, Type typeArray, Assembly module)
		{
			if (src == null)
				return Array.CreateInstance(typeArray, 0);
			else
			{
				var r = Array.CreateInstance(typeArray, src.Length);

				for (var i = 0; i < src.Length; i++)
					r.SetValue(RtConvertValue(src.GetValue(i), typeArray, module), i);

				return r;
			}
		} // func ConvertArray

		#endregion

		#region -- RtLength -----------------------------------------------------------

		/// <summary>Gets the length of a value.</summary>
		/// <param name="v">Value</param>
		/// <returns>Length of the value, or 0 for null.</returns>
		public static int RtLength(object v)
			=> v is null ? 0 : RtLengthCore(v, null);

		internal static object LuaLength(object value, Assembly module, bool wide)
			=> value is LuaTable table ? table.LuaLength(wide)
				: wide ? (object)new LuaInteger(RtLengthCore(value, module)) : RtLengthCore(value, module);

		private static int RtLengthCore(object v, Assembly module)
		{
			switch (v)
			{
				case null:
					throw new LuaRuntimeException("attempt to get length of a nil value", 1, true);
				case LuaTable ta:
					return ta.InternLen();
				case string s:
					return LuaString.Length(s);
				case System.IO.Stream str:
					return unchecked((int)str.Length);
				case System.Collections.ICollection c:
					return c.Count;
				default:
					// The fallback follows CLR getter access, including the declaring type.
					var t = v.GetType();
					var cache = module == null ? publicLengths : moduleLengths.GetOrCreateValue(module);
					if (!cache.TryGetValue(t, out var pi))
						pi = FindLengthProperty(cache, t, module);
					if (pi != null)
						return (int)RtConvertValue(pi.GetValue(LuaEmit.CheckReceiver(v, pi.GetMethod, true)), typeof(int));

					var lt = LuaType.GetType(t);
					throw new LuaRuntimeException(String.Format(Properties.Resources.rsNoLengthOperator, lt.AliasName ?? lt.Name), null);
			}
		} // func RtLengthCore

		private static readonly ConditionalWeakTable<Type, PropertyInfo> publicLengths = new();
		private static readonly ConditionalWeakTable<Assembly, ConditionalWeakTable<Type, PropertyInfo>> moduleLengths = new();

		private static PropertyInfo FindLengthProperty(ConditionalWeakTable<Type, PropertyInfo> cache, Type type, LuaMemberAccess access)
			=> cache.GetOrAdd(type, static (t, module) =>
			{
				var target = LuaType.GetType(t);
				PropertyInfo Getter(string name)
				{
					foreach (var property in target.EnumerateMembers<PropertyInfo>(LuaMethodEnumerate.Dynamic, name, false, module))
						if (LuaMemberAccess.CanAccess(property.GetMethod, module) && property.GetIndexParameters().Length == 0)
							return property;
					return null;
				}
				return Getter("Count") ?? Getter("Length");
			}, access);

		#endregion

		#region -- RtTableSetObjects --------------------------------------------------

		internal static object RtTableSetObjects(LuaTable t, object value, int startIndex)
		{
			if (value is LuaResult r)
			{
				t.ListSize = startIndex - 1 + r.Count;
				for (var i = 0; i < r.Count; i++)
					t.SetArrayValue(startIndex++, LuaStruct.Export(r.Raw(i)), true);
			}
			else if (value is LuaVarArg va)
			{
				t.ListSize = startIndex - 1 + va.Count;
				for (var i = 1; i <= va.Count; i++)
					t.SetArrayValue(startIndex++, LuaStruct.Export(va[i]), true);
			}
			else if (value != null)
				t.SetArrayValue(startIndex, value, true);
			return t;
		} // func RtTableSetObjects

		#endregion

		#region -- RtInvoke -----------------------------------------------------------

		/// <summary></summary>
		/// <param name="ld"></param>
		/// <returns></returns>
		public static bool RtInvokeable(object ld)
			=> ld is Delegate || ld is ILuaMethod || ld is IDynamicMetaObjectProvider;

		internal static LuaResult RtInvokeSite(Func<CallInfo, CallSiteBinder> createInvokeBinder, Action<CallInfo, CallSite> updateCache, object[] args)
		{
			if (args[0] == null)
			{
				// create the delegate
				var signature = new Type[args.Length + 1];
				signature[0] = typeof(CallSite); // CallSite
				for (var i = 1; i < args.Length; i++) // target + arguments
					signature[i] = typeof(object);
				signature[signature.Length - 1] = typeof(object); // return type

				// create a call site
				var callInfo = new CallInfo(args.Length - 1);
				var site = CallSite.Create(Expression.GetDelegateType(signature), createInvokeBinder(callInfo));
				args[0] = site;
				updateCache?.Invoke(callInfo, site);
			}

			// call the site
			var o = args[0];
			var fi = o.GetType().GetTypeInfo().FindDeclaredField("Target", ReflectionFlag.None);
			var dlg = (Delegate)fi.GetValue(o);
			return LuaResult.FromValue(dlg.DynamicInvoke(args));
		} // func RtInvokeSite

		/// <summary>Invoke a callable with explicit value or reference arguments and return its <see cref="LuaResult"/>.</summary>
		/// <param name="target">The function or other callable object.</param>
		/// <param name="args">A null array supplies no arguments. Use default(LuaArgument) for one nil.</param>
		public static object RtInvoke(object target, params LuaArgument[] args)
		{
			var count = args?.Length ?? 0;
			var siteArgs = new object[count + 2];
			siteArgs[1] = target;
			for (var i = 0; i < count; i++)
				siteArgs[i + 2] = args[i].Value;
			return RtInvokeSite(callInfo => new LuaInvokeBinder(null, callInfo), null, siteArgs);
		}

		// Lua has already determined which of these values are snapshots.
		internal static object RtInvokeRaw(object target, params object[] args)
			=> RtInvokeSite(null, callInfo => new LuaInvokeBinder(null, callInfo), null, target, args);

		internal static object RtInvokeSite(CallSite site, Func<CallInfo, CallSiteBinder> createInvokeBinder, Action<CallInfo, CallSite> updateCache, object target, params object[] args)
		{
			// expand args for callsite and target
			var newArgs = new object[args == null ? 2 : args.Length + 2];
			newArgs[0] = site;
			newArgs[1] = target;
			if (args != null)
				Array.Copy(args, 0, newArgs, 2, args.Length);

			// call site
			return RtInvokeSite(createInvokeBinder, updateCache, newArgs);
		} // func RtInvokeSite

		#endregion

		#region -- RtConcatString -----------------------------------------------------

		internal static object RtConcat(object[] args)
		{
			static bool HasConcatMetaMethod(object o, out LuaTable table)
			{
				if (o is LuaTable { MetaTable: { } mt } t && mt["__concat"] is not null)
				{
					table = t;
					return true;
				}

				table = null;
				return false;
			} // func HasConcatMetaMethod

			static string ConcatText(object value)
				=> LuaTable.ConcatString(value) ?? (string)RtConvertValue(value, typeof(string));

			static string ConcatString(string[] strings, int count)
			{
				return count == strings.Length
					? LuaString.Concat(strings)
					: LuaString.Concat(strings[..count]);
			} // func ConcatString

			static object ConcatPart(object[] args, int offset)
			{
				var strings = new string[args.Length - offset];
				var i = offset;
				var j = 0;
				while (i < args.Length)
				{
					var o = args[i++]; // take argument
					if (HasConcatMetaMethod(o, out var table)) // check for table
					{
						if (j > 0) // lhs concat
						{
							o = table.InternConcat(ConcatString(strings, j), table);
							j = 0; // reset list
						}
						else // rhs concat
							return table.InternConcat(table, ConcatPart(args, i));
					}
					
					// add normal string
					strings[j++] = ConcatText(o);
				}

				return ConcatString(strings, j);
			} // func ConcatPart

			// opimize binary operation
			if (args.Length == 2)
			{
				if (HasConcatMetaMethod(args[0], out var tableLhs))
					return tableLhs.InternConcat(tableLhs, args[1]);
				else if (HasConcatMetaMethod(args[1], out var tableRhs))
					return tableRhs.InternConcat(args[0], tableRhs);
				else
					return LuaString.Concat(ConcatText(args[0]), ConcatText(args[1]));
			}
			else // all other versions
				return ConcatPart(args, 0);
		} // func RtConcatString

		#endregion

		#region -- RtInitArray --------------------------------------------------------

		internal static object RtInitArray(Type elementType, object value, Assembly module)
		{
			if (value is LuaTable t) // only the array part
			{
				var length = t.Length;

				// create the array
				var r = Array.CreateInstance(elementType, length);

				// copy the values
				for (var i = 0; i < length; i++)
					r.SetValue(RtConvertValue(t[i + 1], elementType, module), i);

				return r;
			}
			else if (value is LuaResult results)
				return RtInitArray(elementType, LuaResult.RawValues(results), module);
			else if (value is System.Collections.ICollection c)
			{
				// create the array an copy the values
				var r = Array.CreateInstance(elementType, c.Count);
				c.CopyTo(r, 0);

				return r;
			}
			else // create a zero-value array
			{
				var r = Array.CreateInstance(elementType, 1);
				r.SetValue(value is LuaInteger ? RtConvertValue(LuaInteger.ToClr(value), elementType, module) : value, 0);
				return r;
			}
		} // func RtInitArray

		internal static object RtInitArray(Type elementType, object[] values, Assembly module)
		{
			var r = Array.CreateInstance(elementType, values.Length);
			if (values.Length > 0)
			{
				for (var i = 0; i < values.Length; i++)
					r.SetValue(Lua.RtConvertValue(LuaInteger.ToClr(values[i]), elementType, module), i);
			}
			return r;
		} // func RtInitArray

		#endregion

		#region -- RtSetUpValues, RtGetUpValues, RtJoinUpValues -----------------------

		// Nested expression-tree closures link to their enclosing slots through
		// the first strong box. Never hand that array or the module state to Lua.
		private static IEnumerable<object> ScriptUpvalues(object[] locals)
		{
			for (var i = 0; i < locals.Length; i++)
			{
				var slot = locals[i];
				if (slot is StrongBox<ModuleSlot<Assembly>> or StrongBox<ModuleSlot<bool>>)
					continue;
				if (i == 0 && slot is StrongBox<object[]> parent && parent.Value is { Length: > 0 } && parent.Value[0] is IStrongBox)
				{
					foreach (var outer in ScriptUpvalues(parent.Value))
						yield return outer;
				}
				else
					yield return slot;
			}
		}

		private static TResult UpValueChangeEditor<TResult>(object target, Func<object[], TResult> changeClosure, Func<FieldInfo[], TResult> changeClass)
		{
			// first we check for a closure
			if (target.GetType() == ClosureType)
			{
				var locals = ClosureLocalsFieldInfo.GetValue(target) as object[];
				return changeClosure(locals == null ? null : ScriptUpvalues(locals).ToArray());
			}
			else // no closure, thread the members as a closure
			{
				return changeClass(target.GetType().GetRuntimeFields().Where(fi => fi.IsPublic && !fi.IsStatic).ToArray());
			}
		} // func UpValueChangeEditor

		/// <summary>Returns the up-value of the given index.</summary>
		/// <param name="function">Delegate, which upvalue should returned.</param>
		/// <param name="index">1-based index of the upvalue.</param>
		/// <returns>Name, Value pair for the value.</returns>
		public static LuaResult RtGetUpValue(Delegate function, int index)
		{
			if (function == null || function.Target == null)
				return LuaResult.Empty;

			return UpValueChangeEditor(function.Target,
				locals =>
				{
					if (locals != null && index >= 1 && index <= locals.Length)
					{
						object v = locals.GetValue(index - 1);
						if (v is IStrongBox)
							v = ((IStrongBox)v).Value;
						return new LuaResult("var" + index.ToString(), v);
					}
					else
						return LuaResult.Empty;
				},
				fields =>
				{
					if (index >= 1 && index <= fields.Length)
					{
						FieldInfo fi = fields[index - 1];
						return new LuaResult(fi.Name, fi.GetValue(function.Target));
					}
					else
						return LuaResult.Empty;
				});
		} // func RtGetUpValue

		#region -- class UpValueObject ----------------------------------------------------

		///////////////////////////////////////////////////////////////////////////////
		/// <summary></summary>
		private class UpValueObject
		{
			private object value;
			private int index;

			public UpValueObject(object value, int index)
			{
				this.value = value;
				this.index = index;
			} // ctor

			public override bool Equals(object obj)
			{
				UpValueObject uvo = obj as UpValueObject;
				if (uvo == null)
					return false;
				else
					return uvo.value == value && uvo.index == index;
			} // func Equals

			public override int GetHashCode()
			{
				return value.GetHashCode();
			} // func GetHashCode

			public override string ToString()
			{
				return (index == 0 ? "strongbox: " : "class: ") + ((IntPtr)this).ToString();
			} // func ToString

			public static explicit operator IntPtr(UpValueObject o)
			{
				GCHandle h = GCHandle.Alloc(o.value, GCHandleType.Normal);
				try
				{
					return GCHandle.ToIntPtr(h) + o.index;
				}
				finally
				{
					h.Free();
				}
			} // func explicit

			public static explicit operator int(UpValueObject o)
			{
				return ((IntPtr)o).ToInt32();
			} // func explicit

			public static explicit operator long(UpValueObject o)
			{
				return ((IntPtr)o).ToInt64();
			} // func explicit
		} // class UpValueObject

		#endregion

		/// <summary>Simulates the upvalueid function. Becareful, the returned numbers are the current GC-Handle.</summary>
		/// <param name="function">Delegate</param>
		/// <param name="index">1-based index of the upvalue.</param>
		/// <returns>Returns not a Number. It returns a object, that enforces that all operations are break down to operations on the objects.</returns>
		public static object RtUpValueId(Delegate function, int index)
		{
			if (function == null || function.Target == null)
				throw new ArgumentOutOfRangeException();

			return UpValueChangeEditor(function.Target,
				locals =>
				{
					if (locals != null && index >= 1 && index <= locals.Length)
						return new UpValueObject(locals[index - 1], 0);
					else
						throw new ArgumentOutOfRangeException();
				},
				fields =>
				{
					if (index >= 1 && index <= fields.Length)
						return new UpValueObject(function.Target, index);
					else
						throw new ArgumentOutOfRangeException();
				});
		} // func RtUpValueId

		/// <summary>Changes the up-value of a delegate</summary>
		/// <param name="function">Delegate, which will be changed.</param>
		/// <param name="index">1-based index of the upvalue.</param>
		/// <param name="value">New value</param>
		/// <returns>Name of the value, that is changed or null if the function fails.</returns>
		public static string RtSetUpValue(Delegate function, int index, object value)
		{
			if (function == null)
				return null;

			return UpValueChangeEditor(function.Target,
				locals =>
				{
					object strongBox;
					if (locals != null && index >= 1 && index <= locals.Length && (strongBox = locals[index - 1]) != null)
					{
						var tiStrongBox = strongBox.GetType().GetTypeInfo();
						if (tiStrongBox.IsGenericType && tiStrongBox.GetGenericTypeDefinition() == typeof(StrongBox<>))
						{
							Type typeBoxed = tiStrongBox.GenericTypeArguments[0];
							((IStrongBox)strongBox).Value = Lua.RtConvertValue(value, typeBoxed);
							return "var" + index.ToString();
						}
					}
					return null;
				},
				fields =>
				{
					if (index >= 1 && index <= fields.Length)
					{
						FieldInfo fi = fields[index - 1];
						fi.SetValue(function.Target, Lua.RtConvertValue(value, fi.FieldType));
						return fi.Name;
					}
					else
						return null;
				});
		} // func RtSetUpValue

		/// <summary>Make the index1 upvalue refer to index2 upvalue. This only works for closures.</summary>
		/// <param name="function1">Delegate</param>
		/// <param name="index1">1-based index of the upvalue.</param>
		/// <param name="function2">Delegate</param>
		/// <param name="index2">1-based index of the upvalue.</param>
		public static void RtUpValueJoin(Delegate function1, int index1, Delegate function2, int index2)
		{
			// check the functions
			if (function1 == null)
				throw new ArgumentNullException("f1");
			if (function2 == null)
				throw new ArgumentNullException("f2");

			// only closures are allowed
			if (function1.Target.GetType() == ClosureType)
				throw new InvalidOperationException("f1 is not a closure");

			if (function2.Target.GetType() == ClosureType)
				throw new InvalidOperationException("f2 is not a closure");

			// check the indexes
			var locals1 = ClosureLocalsFieldInfo.GetValue(function1.Target) as object[];
			if (locals1 == null || index1 < 1 || index1 > locals1.Length)
				throw new ArgumentOutOfRangeException("index1");

			var locals2 = ClosureLocalsFieldInfo.GetValue(function2.Target) as object[];
			if (locals2 == null || index2 < 1 || index2 > locals2.Length)
				throw new ArgumentOutOfRangeException("index2");

			// re-reference the strongbox
			locals1[index1 - 1] = locals2[index2 - 1];
		} // func RtUpValueJoin

		#endregion

		#region -- Enumerator ---------------------------------------------------------

		private readonly static Func<object, object, LuaResult> funcLuaEnumIterator = new Func<object, object, LuaResult>(LuaEnumIteratorImpl);

		private static LuaResult LuaEnumIteratorImpl(object s, object c)
		{
			var e = (System.Collections.IEnumerator)s;
			return e.MoveNext()
				? LuaResult.FromValue(e.Current)
				: LuaResult.Empty;
		} // func LuaEnumIteratorImpl

		/// <summary>Convert IEnumerator's to lua enumerator-functions.</summary>
		/// <param name="e"></param>
		/// <returns></returns>
		public static LuaResult GetEnumIteratorResult(System.Collections.IEnumerator e)
			=> new LuaResult(funcLuaEnumIterator, e, null);

		#endregion
	} // class Lua

	#endregion
}
