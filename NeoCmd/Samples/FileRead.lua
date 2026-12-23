do
  local reader <close> = clr.System.IO.StreamReader("README.md")
  print(reader:ReadToEnd())
end
