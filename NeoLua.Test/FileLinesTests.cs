using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LuaDLR.Test
{
	[TestClass]
	public class FileLinesTests : TestHelper
	{
		private void TestLines(string code, params object[] expected)
		{
			var path = Path.GetTempFileName();
			try
			{
				File.WriteAllText(path, "first\nsecond\nthird");
				TestCode($"local path = [[{path}]]\n" + code, expected);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void NamedInputReturnsItsOwnHandleForEarlyCleanup()
			=> TestLines("""
				local args = table.pack(io.lines(path))
				local first, before
				do
					local handle <close> = args[4]
					first = args[1](args[2], args[3])
					before = io.type(handle)
				end
				return args.n, type(args[1]), args[2], args[3], first, before, io.type(args[4])
				""", 4, "function", null, null, "first", "file", "closed file");

		[TestMethod]
		public void NamedIteratorReturnsWholeReadsAndClosesAtEof()
			=> TestLines("""
				local iter, state, control, handle <close> = io.lines(path, 'l', '*l')
				local a, b = iter()
				local tail = table.pack(iter(state, a))
				local before = io.type(handle)
				local count = select('#', iter())
				local ok = pcall(iter)
				return a, b, tail.n, tail[1], tail[2], before, count, io.type(handle), ok
				""", "first", "second", 2, "third", null, "file", 0, "closed file", false);

		[TestMethod]
		public void FileIteratorLeavesItsHandleOpen()
			=> TestLines("""
				local f <close> = io.open(path)
				local args = table.pack(f:lines(2, 'l'))
				local iter = args[1]
				local a, b = iter()
				local c, d = iter(nil, a)
				local e, g = iter()
				return args.n, a, b, c, d, e, g, select('#', iter()), io.type(f)
				""", 1, "fi", "rst", "se", "cond", "th", "ird", 0, "file");

		[TestMethod]
		public void DefaultInputIteratorsBorrowTheFileAndBindFormats()
			=> TestLines("""
				local f <close> = io.open(path)
				io.input(f)
				local plain = table.pack(io.lines())
				local args = table.pack(io.lines(nil, 'l', 'l'))
				local first = plain[1]()
				local a, b = args[1]()
				return plain.n, args.n, first, a, b, select('#', args[1]()), io.type(f)
				""", 1, 1, "first", "second", "third", 0, "file");

		[TestMethod]
		public void IteratorKeepsReadingTheInputSelectedAtCreation()
			=> TestLines("""
				local f <close> = io.open(path)
				io.input(f)
				local iter = io.lines()
				local replacement <close> = io.input(path)
				local a = iter()
				local b = io.lines()()
				local c = iter()
				return a, b, c, io.type(f), io.type(replacement)
				""", "first", "first", "second", "file", "file");

		[TestMethod]
		public void FailedFormatEndsTheReadWithoutConsumingMoreInput()
			=> TestLines("""
				local f <close> = io.open(path)
				local iter = f:lines('l', 'l', 'l', 'l', 'a')
				local last = table.pack(iter())
				return last.n, last[3], last[4], select('#', iter()), io.type(f)
				""", 4, "third", null, 0, "file");

		[TestMethod]
		public void ClosedFileRejectsNewAndExistingIterators()
			=> TestLines("""
				local f = io.open(path)
				local iter = f:lines()
				f:close()
				local create = pcall(function() return f:lines() end)
				local read = pcall(iter)
				return create, read
				""", false, false);
	}
}
