using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

namespace InputGhost
{
    public partial class ConfigForm : Form
    {
        public int SelectedModifiers { get; private set; }
        public int SelectedKey { get; private set; }
        public string InputDirectorPath { get; private set; } = string.Empty;

        public ConfigForm(AppConfig currentConfig)
        {
            InitializeComponent();
            SelectedModifiers = currentConfig.HotkeyModifiers;
            SelectedKey = currentConfig.HotkeyKey;
            InputDirectorPath = currentConfig.InputDirectorPath;
            UpdateHotkeyDisplay();
            txtInputDirectorPath.Text = InputDirectorPath;
        }

        private void UpdateHotkeyDisplay()
        {
            var parts = new List<string>();
            if ((SelectedModifiers & 0x0002) != 0) parts.Add("CTRL");
            if ((SelectedModifiers & 0x0001) != 0) parts.Add("ALT");
            if ((SelectedModifiers & 0x0004) != 0) parts.Add("SHIFT");

            string keyName = SelectedKey != 0 ? ((Keys)SelectedKey).ToString() : "";

            txtHotkey.Text = parts.Count > 0 ? string.Join(" + ", parts) + " + " + keyName : keyName;
        }


        private void txtHotkey_KeyDown(object sender, KeyEventArgs e)
        {
            e.SuppressKeyPress = true;

            SelectedModifiers = 0;
            if (e.Control) SelectedModifiers |= 0x0002;
            if (e.Alt) SelectedModifiers |= 0x0001;
            if (e.Shift) SelectedModifiers |= 0x0004;

            SelectedKey = (int)e.KeyCode;

            UpdateHotkeyDisplay();
        }

        private void btnBrowse_Click(object sender, EventArgs e)
        {
            using (var ofd = new OpenFileDialog())
            {
                ofd.Filter = "Executable files (*.exe)|*.exe|All files (*.*)|*.*";
                ofd.Title = "Select Input Director IDCmd.exe";
                if (ofd.ShowDialog() == DialogResult.OK)
                {
                    txtInputDirectorPath.Text = ofd.FileName;
                }
            }
        }

        private void btnSave_Click(object sender, EventArgs e)
        {
            // Validazioni
            if (SelectedKey == 0)
            {
                MessageBox.Show("Select a valid hotkey first.", "InputGhost", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (string.IsNullOrWhiteSpace(txtInputDirectorPath.Text) || !File.Exists(txtInputDirectorPath.Text))
            {
                MessageBox.Show("The Input Director path is invalid or does not exist.", "InputGhost", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // Aggiorna proprietà
            InputDirectorPath = txtInputDirectorPath.Text.Trim();

            this.DialogResult = DialogResult.OK;
            this.Close();
        }

        private void btnCancel_Click(object sender, EventArgs e)
        {
            this.DialogResult = DialogResult.Cancel;
            this.Close();
        }
    }
}
