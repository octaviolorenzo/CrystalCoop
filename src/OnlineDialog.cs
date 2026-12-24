using System;
using System.Drawing;
using System.Windows.Forms;

namespace CrystalCoop
{
    // Ventana que aparece antes del juego: ser anfitrión, unirse a un amigo o jugar sin conexión.
    internal static class OnlineDialog
    {
        // false = cerrar sin abrir el juego.
        public static bool Ask()
        {
            Application.EnableVisualStyles();
            using (var f = new Form())
            {
                f.Text = "CrystalCoop Online";
                f.ClientSize = new Size(380, 178);
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MaximizeBox = f.MinimizeBox = false;
                f.StartPosition = FormStartPosition.CenterScreen;
                f.Font = new Font("Segoe UI", 9.5f);

                var ipLabel = new Label { Text = "Host's IP (only to join)", Left = 16, Top = 18, Width = 170 };
                var ip = new TextBox { Text = Config.Address, Left = 192, Top = 15, Width = 172 };
                var portLabel = new Label { Text = "UDP port", Left = 16, Top = 50, Width = 170 };
                var port = new NumericUpDown { Left = 192, Top = 47, Width = 90, Minimum = 1, Maximum = 65535, Value = Config.Port };
                var host = new Button { Text = "Host (use my save)", Left = 16, Top = 88, Width = 170, Height = 34 };
                var join = new Button { Text = "Join my friend", Left = 194, Top = 88, Width = 170, Height = 34 };
                var solo = new Button { Text = "Play without connection", Left = 16, Top = 130, Width = 348, Height = 32 };
                f.Controls.AddRange(new Control[] { ipLabel, ip, portLabel, port, host, join, solo });

                void Choose(Online.Role role)
                {
                    if (role == Online.Role.Guest && ip.Text.Trim().Length == 0)
                    {
                        MessageBox.Show(f, "Type your friend's Radmin IP first.", f.Text);
                        ip.Focus();
                        return;
                    }
                    Online.As = role;
                    Config.Address = ip.Text.Trim();
                    Config.Port = (int)port.Value;
                    Config.Save();
                    f.DialogResult = DialogResult.OK;
                }
                host.Click += (s, e) => Choose(Online.Role.Host);
                join.Click += (s, e) => Choose(Online.Role.Guest);
                solo.Click += (s, e) => Choose(Online.Role.Off);
                return f.ShowDialog() == DialogResult.OK;
            }
        }

        public static void Fail(string message) =>
            MessageBox.Show("CrystalCoop Online could not start:\n" + message, "CrystalCoop Online", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
