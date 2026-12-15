namespace DxTerminalWindowFixture
{
    using System;
    using System.Drawing;
    using System.IO;
    using System.Text;
    using System.Windows.Forms;

    public sealed class Transport : Form
    {
        private int downs;
        private int ups;
        private int pressed;
        private int released;
        private int selects;
        private int copied;
        private int cut;
        private int pasted;
        private int moved;
        private readonly StringBuilder typed = new StringBuilder();
        private readonly string seed;
        private readonly Timer poll = new Timer();

        [STAThread]
        public static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new Transport(args[0]));
        }

        private Transport(string value)
        {
            seed = value;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(8, 4);
            ClientSize = new Size(960, 720);
            KeyPreview = true;
            poll.Interval = 40;
            poll.Tick += (s, e) =>
            {
                if (!File.Exists("finish"))
                {
                    return;
                }

                poll.Stop();
                bool ok =
                    pressed == 24
                    && released == 24
                    && ups == downs
                    && selects == 3
                    && copied == 2
                    && cut == 1
                    && pasted == 1
                    && moved == 1
                    && typed.ToString() == "markerspawn goecho t\u00e9spawn go";
                File.WriteAllText("result", string.Join(",", ok, pressed, released, downs, ups, selects, copied, cut, pasted, moved, typed.Length));
                Clipboard.SetText(seed);
                Close();
            };
            Shown += (s, e) =>
            {
                if (Clipboard.GetText() != seed)
                {
                    Close();
                    return;
                }
                poll.Start();
                File.WriteAllText("ready", "ok");
            };
        }

        protected override bool IsInputKey(Keys keyData)
        {
            return true;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ++pressed;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ++released;
            }
            if (released == 3)
            {
                Clipboard.SetText("marker failed");
            }
            if (released == 4)
            {
                Clipboard.SetText("marker failed\r\n  at Game.Start () (at Assets/S.cs:1)");
            }
            base.OnMouseUp(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            ++downs;
            if (e.KeyCode == Keys.Down)
            {
                ++moved;
            }
            if (e.Control)
            {
                switch (e.KeyCode)
                {
                    case Keys.A:
                        ++selects;
                        break;
                    case Keys.C:
                        ++copied;
                        Clipboard.SetText(copied == 1 ? "MARKER" : "Bot \U0001f916 \U0001f512");
                        break;
                    case Keys.X:
                        ++cut;
                        Clipboard.SetText("marker");
                        break;
                    case Keys.V:
                        if (Clipboard.GetText() == "marker")
                        {
                            ++pasted;
                        }
                        break;
                }
            }
            base.OnKeyDown(e);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            if (!char.IsControl(e.KeyChar))
            {
                typed.Append(e.KeyChar);
            }
            base.OnKeyPress(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            ++ups;
            base.OnKeyUp(e);
        }
    }
}
