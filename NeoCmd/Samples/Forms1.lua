local Application <const> = clr.System.Windows.Forms.Application;
local Form <const> = clr.System.Windows.Forms.Form;
local Button <const> = clr.System.Windows.Forms.Button;
local MessageBox <const> = clr.System.Windows.Forms.MessageBox;
local MessageBoxButtons <const> = clr.System.Windows.Forms.MessageBoxButtons;
local MessageBoxIcon <const> = clr.System.Windows.Forms.MessageBoxIcon;
local String <const> = clr.System.String;
local Brushes <const> = clr.System.Drawing.Brushes;

local iClicked : int = 0;

Application.EnableVisualStyles();

do
	local frm : Form <close> = Form()
	local cmd : Button <close> = Button()
	frm.Text = 'Hallo Welt!';
	cmd.Text = 'Click';
	cmd.Left = 16;
	cmd.Top = 16;
	cmd.Click:add(
		function (sender, e) : void
		  iClicked = iClicked + 1;
		  MessageBox.Show(frm, String.Format('Clicked {0:N0} times!', iClicked), 'Lua', MessageBoxButtons.OK, MessageBoxIcon.Information);
		end);
	frm.Paint:add(
	    function (sender, e) : void
		  e.Graphics:FillRectangle(Brushes.Lime, 10, 10, 100, 100);
		end);
	frm.Controls:Add(cmd);
	Application.Run(frm);
end;