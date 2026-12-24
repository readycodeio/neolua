local function text()
  return "Hello", "World"
end

local function show(...)
  local values = table.pack(...)
  for i = 1, values.n do
    print(values[i])
  end
end

show(text())

local words = clr.System.Collections.Generic.List[clr.string]()
words:Add("Hello")
words:Add("World")
for word in words do
  print(word)
end