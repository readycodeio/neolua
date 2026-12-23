
local t = {};
-- The C implementation of Lua was faster here.
for i = 1,10000,1 do
	t[i] = i;
end;

-- The C implementation of Lua was slow in this test.
for i = 1,100,1 do
	table.remove(t, i + 1000);
end;
for i = 1,100,1 do
	table.insert(t, i + 1000, 1);
end;

-- The C implementation of Lua was faster here.
local sum = 0;
for i = 1,10000,1 do
	sum = sum + t[i];
end;