local sum = 0;
local t = { 1, 20, 300, 4000 }
for _, value in pairs(t) do
	sum = sum + value;
end;
return sum;