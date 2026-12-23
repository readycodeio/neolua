using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LuaDLR.Test
{
	[TestClass]
	public class GenericForCloseTests : TestHelper
	{
		private const string Helpers = """
			local trace = ''
			local function resource(name)
				return setmetatable({}, {__close = function(_, reason)
					trace = trace .. name .. (reason or '')
				end})
			end
			local function step(limit, previous)
				if previous < limit then return previous + 1, 'value' end
				trace = trace .. 'E'
			end

			""";

		[TestMethod]
		[DataRow(0, "FEC")]
		[DataRow(2, "F1valueB2valueBEC")]
		public void ClosesOnceAfterExhaustion(int limit, string expected)
			=> TestCode(Helpers + $$"""
				local function factory()
					trace = trace .. 'F'
					return step, {{limit}}, 0, resource('C'), resource('ignored')
				end
				for i, v in factory() do
					local inner <close> = resource('B')
					trace = trace .. i .. v
				end
				return trace
				""", expected);

		[TestMethod]
		public void OnlyFinalExpressionExpandsAndAllAreEvaluatedOnce()
			=> TestCode(Helpers + """
				local function first()
					trace = trace .. 'F'
					return step, 99, 99, resource('ignored')
				end
				local function tail()
					trace = trace .. 'T'
					return 1, 0, resource('C')
				end
				for i in first(), tail() do trace = trace .. i end
				for i in step, (tail()), 0, false, first() do trace = trace .. i end
				return trace
				""", "FT1ECTF1E");

		[TestMethod]
		[DataRow("break", "1BC")]
		[DataRow("goto done", "1BC")]
		[DataRow("return trace", "1")]
		public void ClosesBetweenBodyAndEnclosingLocals(string exit, string returned)
			=> TestCode(Helpers + $$"""
				local function run(...)
					local outer <close> = resource('A')
					for i in ... do
						local inner <close> = resource('B')
						trace = trace .. i
						{{exit}}
					end
					::done::
					return trace
				end
				local result = run(step, 2, 0, resource('C'))
				return trace, result
				""", "1BCA", returned);

		[TestMethod]
		public void ValidatesFourthValueBeforeCallingIterator()
			=> TestCode(Helpers + """
				local function nextItem() trace = trace .. 'wrong' end
				local ok, err = pcall(function()
					for i in nextItem, nil, nil, {} do end
				end)
				return ok, trace, string.find(err or '', "variable '(for state)' got a non-closable value", 1, true) ~= nil
				""", false, "", true);

		[TestMethod]
		[DataRow("function() error('step', 0) end", "step", "Cstep")]
		[DataRow("step", "body", "BbodyCbody")]
		public void ClosesOnIteratorOrBodyFailure(string iterator, string error, string expected)
			=> TestCode(Helpers + $$"""
				local ok, err = pcall(function()
					for i in {{iterator}}, 2, 0, resource('C') do
						local inner <close> = resource('B')
						error('body', 0)
					end
				end)
				return ok, err, trace
				""", false, error, expected);

		[TestMethod]
		public void RetainsClosingValueAcrossYields()
			=> TestCode(Helpers + """
				local co = coroutine.create(function()
					for i in step, 2, 0, resource('C') do
						coroutine.yield(i)
					end
				end)
				local ok1, a = coroutine.resume(co)
				local before = trace
				local ok2, b = coroutine.resume(co)
				local during = trace
				local ok3 = coroutine.resume(co)
				return ok1, a, before, ok2, b, during, ok3, trace
				""", true, 1, "", true, 2, "", true, "EC");
	}
}
