using HeartLink.Core;
using HeartLink.Hub.Outputs;

namespace HeartLink.Hub.UI;

/// <summary>All settings in a property grid; changes apply when you press OK.</summary>
sealed class SettingsForm : Form
{
    readonly PropertyGrid _grid;
    public AppConfig Result { get; }

    public SettingsForm(AppConfig config)
    {
        Result = config;
        Text = "HeartLink settings";
        Icon = Theme.HeartIcon(Theme.Heart);
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(560, 640);
        MinimumSize = new Size(420, 400);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Background;
        ShowInTaskbar = false;

        _grid = new PropertyGrid
        {
            Dock = DockStyle.Fill,
            SelectedObject = config,
            PropertySort = PropertySort.Categorized,
            ToolbarVisible = false,
            HelpVisible = true,
            BackColor = Theme.Background,
            ViewBackColor = Theme.Card,
            ViewForeColor = Theme.Text,
            ViewBorderColor = Theme.CardBorder,
            LineColor = Theme.Background,
            CategoryForeColor = Theme.Text,
            CategorySplitterColor = Theme.Background,
            HelpBackColor = Theme.Background,
            HelpForeColor = Theme.Muted,
            HelpBorderColor = Theme.CardBorder,
            SelectedItemWithFocusBackColor = Theme.Heart,
            SelectedItemWithFocusForeColor = Color.White,
            DisabledItemForeColor = Theme.Muted,
        };

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 8, 10, 8), BackColor = Theme.Background };
        var ok = Theme.MakeButton("OK");
        var cancel = Theme.MakeButton("Cancel");
        var defaults = Theme.MakeButton("Default avatar parameters");
        ok.Click += (_, _) => { if (ValidateSettings(out var msg)) { DialogResult = DialogResult.OK; } else MessageBox.Show(this, msg, "HeartLink"); };
        cancel.DialogResult = DialogResult.Cancel;
        defaults.Click += (_, _) => { Result.AvatarParams = AppConfig.DefaultAvatarParams.ToArray(); _grid.Refresh(); };
        buttons.Controls.AddRange([ok, cancel, defaults]);
        AcceptButton = ok;
        CancelButton = cancel;

        Controls.Add(_grid);
        Controls.Add(buttons);
    }

    bool ValidateSettings(out string message)
    {
        VrcOutput.ParseParams(Result.AvatarParams, out var bad);
        if (bad.Count > 0)
        {
            message = "These avatar parameter lines are not valid (use Name=kind):\n\n" + string.Join("\n", bad) +
                      "\n\nKinds: int, float01, float11, ones, tens, hundreds, connected, toggle, pulse.";
            return false;
        }
        if (Result.DiscordEnabled && !string.IsNullOrWhiteSpace(Result.DiscordClientId) && !ulong.TryParse(Result.DiscordClientId.Trim(), out _))
        {
            message = "The Discord Application ID is a long number, like 1234567890123456789.";
            return false;
        }
        message = "";
        return true;
    }
}

/// <summary>Lists paired watches and lets you remove one (it must pair again).</summary>
sealed class DevicesForm : Form
{
    public DevicesForm(PairingManager pairing)
    {
        Text = "Paired watches";
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(440, 280);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Background;
        ShowInTaskbar = false;
        MinimizeBox = MaximizeBox = false;

        var list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            BackColor = Theme.Card,
            ForeColor = Theme.Text,
            BorderStyle = BorderStyle.None,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
        };
        list.Columns.Add("Watch", 160);
        list.Columns.Add("Paired", 120);
        list.Columns.Add("Last seen", 130);

        void Fill()
        {
            list.Items.Clear();
            foreach (var d in pairing.Devices)
            {
                var item = new ListViewItem([d.Name, d.PairedUtc.ToLocalTime().ToString("g"), d.LastSeenUtc?.ToLocalTime().ToString("g") ?? "-"]) { Tag = d };
                list.Items.Add(item);
            }
        }
        Fill();

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 8, 10, 8), BackColor = Theme.Background };
        var close = Theme.MakeButton("Close");
        close.DialogResult = DialogResult.OK;
        var remove = Theme.MakeButton("Remove selected");
        remove.Click += (_, _) =>
        {
            if (list.SelectedItems.Count == 0) return;
            var d = (PairedDevice)list.SelectedItems[0].Tag!;
            if (MessageBox.Show(this, $"Remove \"{d.Name}\"? It will have to pair again.", "HeartLink", MessageBoxButtons.YesNo) == DialogResult.Yes)
            {
                pairing.Remove(d);
                Fill();
            }
        };
        buttons.Controls.AddRange([close, remove]);
        CancelButton = close;

        Controls.Add(list);
        Controls.Add(buttons);
    }
}
