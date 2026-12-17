using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Windows.Automation;

namespace StickyAccounts
{
    [DataContract]
    public sealed class Account
    {
        [DataMember] public string Name;
        [DataMember] public string UserName;
        [DataMember] public string Password;
    }

    [DataContract]
    public sealed class AccountData
    {
        [DataMember] public List<Account> Accounts = new List<Account>();
    }

    internal static class Storage
    {
        internal const int Limit = 10;
        internal static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StickyAccounts");
        internal static readonly string FilePath = Path.Combine(Folder, "accounts.dat");
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("StickyAccounts.v1");

        internal static byte[] Serialize(AccountData data)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(AccountData)).WriteObject(stream, data);
                return stream.ToArray();
            }
        }

        internal static AccountData Deserialize(byte[] bytes)
        {
            using (MemoryStream stream = new MemoryStream(bytes))
            {
                AccountData data = (AccountData)new DataContractJsonSerializer(typeof(AccountData)).ReadObject(stream);
                if (data == null || data.Accounts == null || data.Accounts.Count > Limit || data.Accounts.Exists(a => a == null))
                    throw new InvalidDataException("账号数据格式无效。");
                return data;
            }
        }

        internal static byte[] Protect(byte[] bytes)
        {
            return ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
        }

        internal static byte[] Unprotect(byte[] bytes)
        {
            return ProtectedData.Unprotect(bytes, Entropy, DataProtectionScope.CurrentUser);
        }

        internal static AccountData Load()
        {
            return LoadFrom(FilePath);
        }

        internal static AccountData LoadFrom(string path)
        {
            if (!File.Exists(path)) return new AccountData();
            return Deserialize(Unprotect(File.ReadAllBytes(path)));
        }

        internal static void Save(AccountData data) { SaveTo(data, FilePath); }

        internal static void SaveTo(AccountData data, string path)
        {
            if (data.Accounts.Count > Limit) throw new InvalidOperationException("最多只能保存 10 组账号。");
            byte[] encrypted = Protect(Serialize(data));
            string folder = Path.GetDirectoryName(path);
            Directory.CreateDirectory(folder);
            string temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (FileStream stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(encrypted, 0, encrypted.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    internal sealed class MainWindow : Form
    {
        private static readonly Color Ink = Color.FromArgb(43, 48, 47);
        private static readonly Color Muted = Color.FromArgb(111, 117, 106);
        private static readonly Color Paper = Color.FromArgb(255, 251, 231);
        private static readonly Color Line = Color.FromArgb(232, 226, 198);
        private AccountData data;
        private FlowLayoutPanel rows;
        private Label count;
        private Label status;
        private System.Windows.Forms.Timer clipboardTimer;
        private uint clipboardSequence;
        private bool clipboardPending;
        private readonly PasswordClickPaste clickPaste;

        [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();

        internal MainWindow(AccountData initialData)
        {
            data = initialData;
            Text = "随手账号便签";
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = Paper;
            ForeColor = Ink;
            ClientSize = new Size(400, 350);
            MinimumSize = new Size(385, 280);
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            ShowInTaskbar = true;

            Panel header = new Panel { Dock = DockStyle.Top, Width = ClientSize.Width, Height = 76 };
            Label title = new Label { Text = "随手账号便签", AutoSize = true, Font = new Font(Font.FontFamily, 14F, FontStyle.Bold), Location = new Point(12, 10) };
            Label subtitle = new Label { Text = "常用账号，点击即可复制", AutoSize = true, ForeColor = Muted, Location = new Point(15, 46) };
            Button add = MakeButton("＋ 添加账号", true);
            add.Name = "addAccountButton";
            add.Size = new Size(105, 34);
            add.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            add.Location = new Point(ClientSize.Width - 119, 18);
            add.Click += delegate { AddAccount(); };
            header.Controls.AddRange(new Control[] { title, subtitle, add });

            Panel footer = new Panel { Dock = DockStyle.Bottom, Width = ClientSize.Width, Height = 54 };
            count = new Label { AutoSize = true, ForeColor = Muted, Location = new Point(15, 4) };
            status = new Label { AutoSize = false, ForeColor = Muted, Location = new Point(15, 25), Width = ClientSize.Width - 30, Height = 26, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top, Text = "密码保存在当前 Windows 账户下" };
            footer.Controls.AddRange(new Control[] { count, status });

            rows = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(14, 0, 14, 0) };
            rows.Resize += delegate { ResizeRows(); };
            Controls.Add(rows);
            Controls.Add(footer);
            Controls.Add(header);

            clipboardTimer = new System.Windows.Forms.Timer { Interval = 30000 };
            clickPaste = new PasswordClickPaste(this, delegate { return clipboardPending && GetClipboardSequenceNumber() == clipboardSequence; }, delegate(string message) { status.Text = message; });
            clipboardTimer.Tick += delegate { ClearCopiedPassword(); };
            FormClosing += delegate { ClearCopiedPassword(); clickPaste.Dispose(); };
            RefreshRows();
        }

        private static Button MakeButton(string text, bool primary)
        {
            Button button = new Button { Text = text, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, TabStop = true, BackColor = primary ? Ink : Color.FromArgb(255, 253, 242), ForeColor = primary ? Color.White : Ink, Font = new Font("Microsoft YaHei UI", 8.5F, primary ? FontStyle.Bold : FontStyle.Regular) };
            button.FlatAppearance.BorderColor = primary ? Ink : Line;
            button.FlatAppearance.BorderSize = 1;
            return button;
        }

        private void RefreshRows()
        {
            rows.SuspendLayout();
            while (rows.Controls.Count > 0) rows.Controls[0].Dispose();
            count.Text = "已保存 " + data.Accounts.Count + " / " + Storage.Limit + " 组";
            if (data.Accounts.Count == 0)
            {
                Label empty = new Label { Text = "还没有保存账号\n\n点击右上角「添加账号」开始使用", TextAlign = ContentAlignment.MiddleCenter, ForeColor = Muted, Height = 125, Width = 350 };
                rows.Controls.Add(empty);
            }
            for (int i = 0; i < data.Accounts.Count; i++)
            {
                int index = i;
                Account account = data.Accounts[index];
                Panel card = new Panel { Width = 350, Height = 100, Margin = new Padding(0, 0, 0, 8), BackColor = Color.FromArgb(255, 253, 243) };
                card.Paint += delegate(object sender, PaintEventArgs e) { using (Pen pen = new Pen(Line)) e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1); };
                Label name = new Label { Text = account.Name, AutoEllipsis = true, Font = new Font(Font.FontFamily, 10F, FontStyle.Bold), Location = new Point(12, 8), Size = new Size(165, 23) };
                Label user = new Label { Text = "账号  " + account.UserName, AutoEllipsis = true, ForeColor = Muted, Location = new Point(12, 35), Size = new Size(128, 23) };
                Label password = new Label { Text = "密码  ••••••••", ForeColor = Muted, Location = new Point(12, 66), Size = new Size(150, 23) };
                Button copyUser = MakeButton("复制账号", false);
                Button copyPassword = MakeButton("复制密码", false);
                Button edit = MakeButton("编辑", false);
                copyUser.Name = "copyAccountButton";
                copyPassword.Name = "copyPasswordButton";
                edit.Name = "editAccountButton";
                copyUser.Size = copyPassword.Size = new Size(78, 30);
                edit.Size = new Size(54, 27);
                copyUser.Anchor = copyPassword.Anchor = edit.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                copyUser.Location = new Point(176, 32);
                copyPassword.Location = new Point(260, 32);
                edit.Location = new Point(284, 67);
                copyUser.Click += delegate { CopyText(account.UserName, false); };
                copyPassword.Click += delegate { CopyText(account.Password, true); };
                edit.Click += delegate { EditAccount(index); };
                card.Controls.AddRange(new Control[] { name, user, password, copyUser, copyPassword, edit });
                rows.Controls.Add(card);
            }
            ResizeRows();
            rows.ResumeLayout();
        }

        private void ResizeRows()
        {
            int width = Math.Max(320, rows.ClientSize.Width - rows.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth);
            foreach (Control row in rows.Controls) row.Width = width;
        }

        private void AddAccount()
        {
            clickPaste.Cancel();
            if (data.Accounts.Count >= Storage.Limit) { MessageBox.Show(this, "最多保存 10 组账号，请先删除一组。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            using (AccountDialog dialog = new AccountDialog(null))
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    data.Accounts.Add(dialog.Result);
                    if (!Save()) data.Accounts.RemoveAt(data.Accounts.Count - 1);
                    RefreshRows();
                }
        }

        private void EditAccount(int index)
        {
            clickPaste.Cancel();
            using (AccountDialog dialog = new AccountDialog(data.Accounts[index]))
            {
                DialogResult result = dialog.ShowDialog(this);
                if (result == DialogResult.OK)
                {
                    Account old = data.Accounts[index];
                    data.Accounts[index] = dialog.Result;
                    if (!Save()) data.Accounts[index] = old;
                    RefreshRows();
                }
                else if (result == DialogResult.Abort)
                {
                    Account old = data.Accounts[index];
                    data.Accounts.RemoveAt(index);
                    if (!Save()) data.Accounts.Insert(index, old);
                    RefreshRows();
                }
            }
        }

        private bool Save()
        {
            try { Storage.Save(data); status.Text = "已安全保存到本机"; return true; }
            catch (Exception ex) { MessageBox.Show(this, "保存失败，原有数据未被覆盖。\n\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); return false; }
        }

        private void CopyText(string value, bool password)
        {
            clickPaste.Cancel();
            if (String.IsNullOrEmpty(value)) { status.Text = "该项内容为空"; return; }
            try
            {
                Clipboard.SetText(value);
                clipboardTimer.Stop();
                clipboardPending = password;
                if (password)
                {
                    clipboardSequence = GetClipboardSequenceNumber();
                    clipboardTimer.Interval = 30000;
                    clipboardTimer.Start();
                    status.Text = clickPaste.Arm() ? "点击密码框自动填入（30 秒内）" : "已复制，请手动粘贴";
                }
                else status.Text = "账号已复制";
            }
            catch (ExternalException) { MessageBox.Show(this, "剪贴板正被其他程序占用，请稍后重试。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void ClearCopiedPassword()
        {
            clipboardTimer.Stop();
            clickPaste.Cancel();
            if (!clipboardPending) return;
            try
            {
                if (GetClipboardSequenceNumber() == clipboardSequence) Clipboard.Clear();
                clipboardPending = false;
                status.Text = "密码剪贴板已清理或被其他内容替换";
            }
            catch (ExternalException)
            {
                status.Text = "暂时无法清理剪贴板，将再次尝试";
                clipboardTimer.Interval = 2000;
                clipboardTimer.Start();
            }
        }
    }

    // The global mouse hook is installed only while a copied password is awaiting a click.
    internal sealed class PasswordClickPaste : IDisposable
    {
        private delegate IntPtr MouseHook(int code, IntPtr message, IntPtr data);
        private readonly Form owner;
        private readonly Func<bool> clipboardUnchanged;
        private readonly Action<string> notify;
        private readonly MouseHook hookCallback;
        private readonly System.Windows.Forms.Timer delay;
        private IntPtr hook;
        private Point clickedPoint;
        private IntPtr clickedRoot;
        private int generation;
        private int acceptingClicks;

        [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X; public int Y; }
        [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int dx, dy; public uint mouseData, flags, time; public UIntPtr extraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct KeyboardInput { public ushort key, scan; public uint flags, time; public UIntPtr extraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct HardwareInput { public uint message; public ushort low, high; }
        [StructLayout(LayoutKind.Explicit)] private struct InputUnion
        {
            [FieldOffset(0)] public MouseInput mouse;
            [FieldOffset(0)] public KeyboardInput keyboard;
            [FieldOffset(0)] public HardwareInput hardware;
        }
        [StructLayout(LayoutKind.Sequential)] private struct Input { public uint type; public InputUnion data; }

        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int type, MouseHook callback, IntPtr module, uint threadId);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr handle);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr handle, int code, IntPtr message, IntPtr data);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(NativePoint point);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr handle, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);

        internal PasswordClickPaste(Form owner, Func<bool> clipboardUnchanged, Action<string> notify)
        {
            this.owner = owner;
            this.clipboardUnchanged = clipboardUnchanged;
            this.notify = notify;
            hookCallback = OnMouse;
            delay = new System.Windows.Forms.Timer { Interval = 180 };
            delay.Tick += CheckClickedTarget;
        }

        internal bool Arm()
        {
            Cancel();
            hook = SetWindowsHookEx(14, hookCallback, GetModuleHandle(null), 0);
            if (hook != IntPtr.Zero) Interlocked.Exchange(ref acceptingClicks, 1);
            return hook != IntPtr.Zero;
        }

        internal void Cancel()
        {
            Interlocked.Increment(ref generation);
            Interlocked.Exchange(ref acceptingClicks, 0);
            delay.Stop();
            if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        }

        private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
        {
            if (code >= 0 && Interlocked.CompareExchange(ref acceptingClicks, 0, 0) == 1 && message.ToInt32() == 0x0202 && (Marshal.ReadInt32(data, 12) & 1) == 0)
            {
                NativePoint point = new NativePoint { X = Marshal.ReadInt32(data), Y = Marshal.ReadInt32(data, 4) };
                IntPtr target = WindowFromPoint(point);
                uint processId;
                GetWindowThreadProcessId(target, out processId);
                if (target != IntPtr.Zero && processId != (uint)Process.GetCurrentProcess().Id)
                {
                    clickedPoint = new Point(point.X, point.Y);
                    clickedRoot = GetAncestor(target, 2);
                    Interlocked.Increment(ref generation);
                    delay.Stop();
                    delay.Start();
                }
            }
            return CallNextHookEx(hook, code, message, data);
        }

        private void CheckClickedTarget(object sender, EventArgs e)
        {
            delay.Stop();
            int currentGeneration = generation;
            Point point = clickedPoint;
            IntPtr root = clickedRoot;
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool matches = false;
                AutomationElement clicked = null;
                try
                {
                    if (root != IntPtr.Zero && GetForegroundWindow() == root)
                    {
                        clicked = AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y));
                        AutomationElement focused = AutomationElement.FocusedElement;
                        for (int i = 0; clicked != null && i < 6 && !clicked.Current.IsPassword; i++) clicked = TreeWalker.ControlViewWalker.GetParent(clicked);
                        matches = clicked != null && focused != null && clicked.Current.IsPassword && focused.Current.IsPassword && SameElement(clicked, focused);
                    }
                }
                catch (Exception) { matches = false; }
                if (currentGeneration != Interlocked.CompareExchange(ref generation, 0, 0) || Interlocked.CompareExchange(ref acceptingClicks, 0, 1) != 1) return;
                uint sent = 0;
                try
                {
                    AutomationElement focused = AutomationElement.FocusedElement;
                    bool valid = matches && focused != null && focused.Current.IsPassword && SameElement(clicked, focused)
                        && GetForegroundWindow() == root && clipboardUnchanged()
                        && currentGeneration == Interlocked.CompareExchange(ref generation, 0, 0);
                    if (valid)
                    {
                        Input[] inputs = new Input[] { Key(0x11, false), Key(0x56, false), Key(0x56, true), Key(0x11, true) };
                        sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Input)));
                    }
                }
                catch (Exception) { sent = 0; }
                try
                {
                    owner.BeginInvoke((Action)delegate
                    {
                        if (currentGeneration != generation || hook == IntPtr.Zero) return;
                        Cancel();
                        notify(sent == 4 ? "已尝试自动填入密码" : "未能自动填入，请手动粘贴");
                    });
                }
                catch (InvalidOperationException) { }
            });
        }

        private static bool SameElement(AutomationElement a, AutomationElement b)
        {
            int[] first = a.GetRuntimeId();
            int[] second = b.GetRuntimeId();
            if (first == null || second == null || first.Length != second.Length) return false;
            for (int i = 0; i < first.Length; i++) if (first[i] != second[i]) return false;
            return true;
        }

        private static Input Key(ushort key, bool up)
        {
            Input input = new Input { type = 1 };
            input.data.keyboard = new KeyboardInput { key = key, flags = up ? 2U : 0U };
            return input;
        }

        public void Dispose() { Cancel(); delay.Dispose(); }
    }

    internal sealed class AccountDialog : Form
    {
        private TextBox name;
        private TextBox user;
        private TextBox password;
        internal Account Result { get; private set; }

        internal AccountDialog(Account original)
        {
            Text = original == null ? "添加账号" : "编辑账号";
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = Color.FromArgb(255, 251, 231);
            ForeColor = Color.FromArgb(43, 48, 47);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(405, 304);
            name = AddField("名称", 22, original == null ? "" : original.Name);
            user = AddField("账号", 90, original == null ? "" : original.UserName);
            password = AddField("密码", 158, original == null ? "" : original.Password);
            password.UseSystemPasswordChar = true;
            CheckBox show = new CheckBox { Text = "显示密码", AutoSize = true, Location = new Point(290, 159) };
            show.CheckedChanged += delegate { password.UseSystemPasswordChar = !show.Checked; };
            Controls.Add(show);
            Button save = new Button { Text = "保存", Size = new Size(82, 32), Location = new Point(297, 251), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(43, 48, 47), ForeColor = Color.White };
            save.Click += delegate
            {
                if (String.IsNullOrWhiteSpace(name.Text)) { MessageBox.Show(this, "请填写名称。", Text); name.Focus(); return; }
                if (String.IsNullOrEmpty(user.Text) && String.IsNullOrEmpty(password.Text)) { MessageBox.Show(this, "请至少填写账号或密码。", Text); return; }
                Result = new Account { Name = name.Text.Trim(), UserName = user.Text, Password = password.Text };
                DialogResult = DialogResult.OK;
                Close();
            };
            Button cancel = new Button { Text = "取消", Size = new Size(75, 32), Location = new Point(212, 251), DialogResult = DialogResult.Cancel };
            Controls.Add(save);
            Controls.Add(cancel);
            AcceptButton = save;
            CancelButton = cancel;
            if (original != null)
            {
                Button delete = new Button { Text = "删除", Size = new Size(75, 32), Location = new Point(25, 251), ForeColor = Color.Firebrick };
                delete.Click += delegate { if (MessageBox.Show(this, "确定删除这组账号和密码吗？", "确认删除", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) { DialogResult = DialogResult.Abort; Close(); } };
                Controls.Add(delete);
            }
        }

        private TextBox AddField(string label, int top, string value)
        {
            Controls.Add(new Label { Text = label, AutoSize = true, Location = new Point(23, top) });
            TextBox box = new TextBox { Text = value ?? "", Location = new Point(25, top + 24), Size = new Size(354, 28), MaxLength = 1000 };
            Controls.Add(box);
            return box;
        }
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--self-test") return SelfTest();
            using (Mutex mutex = new Mutex(true, "Local\\StickyAccounts.SingleInstance", out boolCreated))
            {
                if (!boolCreated) { MessageBox.Show("账号便签已在运行，请点击任务栏中的窗口按钮。", "随手账号便签"); return 0; }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                try { Application.Run(new MainWindow(Storage.Load())); }
                catch (Exception ex) { MessageBox.Show("无法读取或运行账号便签，现有数据不会被覆盖。\n\n" + ex.Message, "随手账号便签", MessageBoxButtons.OK, MessageBoxIcon.Error); return 1; }
            }
            return 0;
        }

        private static bool boolCreated;

        private static int SelfTest()
        {
            string testPath = Path.Combine(Environment.CurrentDirectory, "StickyAccounts-test-" + Guid.NewGuid().ToString("N") + ".dat");
            try
            {
                AccountData input = new AccountData();
                input.Accounts.Add(new Account { Name = "测试", UserName = "alice@example.com", Password = "secret-测试" });
                byte[] encrypted = Storage.Protect(Storage.Serialize(input));
                if (Encoding.UTF8.GetString(encrypted).Contains("secret-")) throw new Exception("Plaintext found in encrypted data");
                AccountData output = Storage.Deserialize(Storage.Unprotect(encrypted));
                if (output.Accounts.Count != 1 || output.Accounts[0].Password != input.Accounts[0].Password || output.Accounts[0].Name != input.Accounts[0].Name) throw new Exception("Round trip failed");
                Storage.SaveTo(input, testPath);
                if (Encoding.UTF8.GetString(File.ReadAllBytes(testPath)).Contains("secret-")) throw new Exception("Plaintext found in saved file");
                input.Accounts[0].Password = "updated";
                Storage.SaveTo(input, testPath);
                if (Storage.LoadFrom(testPath).Accounts[0].Password != "updated") throw new Exception("Save and replace failed");
                for (int i = 1; i < 10; i++) input.Accounts.Add(new Account());
                Storage.SaveTo(input, testPath);
                if (Storage.LoadFrom(testPath).Accounts.Count != 10) throw new Exception("Ten accounts failed");
                input.Accounts.Add(new Account());
                bool rejected = false;
                try { Storage.Deserialize(Storage.Serialize(input)); } catch (InvalidDataException) { rejected = true; }
                if (!rejected) throw new Exception("Account limit failed");
                rejected = false;
                try { Storage.SaveTo(input, testPath); } catch (InvalidOperationException) { rejected = true; }
                if (!rejected || Storage.LoadFrom(testPath).Accounts.Count != 10) throw new Exception("Limit or preservation failed");
                Application.EnableVisualStyles();
                using (MainWindow window = new MainWindow(output))
                {
                    if (!window.TopMost || !window.ShowInTaskbar || Math.Abs(window.Opacity - 1.0) > 0.01 || window.ClientSize.Width > 400 || window.ClientSize.Height > 350) throw new Exception("Window settings failed");
                    window.Show();
                    Application.DoEvents();
                    if (!window.IsHandleCreated) throw new Exception("Window creation failed");
                    Control[] buttons = window.Controls.Find("addAccountButton", true);
                    if (buttons.Length != 1 || buttons[0].Right > buttons[0].Parent.ClientSize.Width || buttons[0].Left < 0) throw new Exception("Add account button is outside its container");
                    window.Size = window.MinimumSize;
                    Application.DoEvents();
                    if (buttons[0].Right > buttons[0].Parent.ClientSize.Width || buttons[0].Left < 0) throw new Exception("Add account button is outside the resized window");
                    foreach (string buttonName in new string[] { "copyAccountButton", "copyPasswordButton", "editAccountButton" })
                    {
                        Control[] found = window.Controls.Find(buttonName, true);
                        if (found.Length != 1 || found[0].Left < 0 || found[0].Right > found[0].Parent.ClientSize.Width) throw new Exception("Account action button is outside the resized card: " + buttonName);
                    }
                    using (PasswordClickPaste paste = new PasswordClickPaste(window, delegate { return true; }, delegate(string message) { }))
                    {
                        if (!paste.Arm()) throw new Exception("Mouse hook could not be installed");
                        paste.Cancel();
                    }
                    bool dialogOpened = false;
                    using (System.Windows.Forms.Timer dialogTimer = new System.Windows.Forms.Timer { Interval = 200 })
                    {
                        dialogTimer.Tick += delegate
                        {
                            foreach (Form form in Application.OpenForms)
                            {
                                if (form is AccountDialog) { dialogOpened = true; dialogTimer.Stop(); form.Close(); break; }
                            }
                        };
                        dialogTimer.Start();
                        ((Button)buttons[0]).PerformClick();
                        dialogTimer.Stop();
                    }
                    if (!dialogOpened) throw new Exception("Add account dialog did not open");
                    window.WindowState = FormWindowState.Minimized;
                    Application.DoEvents();
                    if (window.WindowState != FormWindowState.Minimized) throw new Exception("Minimize failed");
                    window.WindowState = FormWindowState.Normal;
                    Application.DoEvents();
                    if (window.WindowState != FormWindowState.Normal) throw new Exception("Restore failed");
                    window.Close();
                }
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.ToString()); return 1; }
            finally { if (File.Exists(testPath)) File.Delete(testPath); }
        }
    }
}
