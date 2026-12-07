using System.Security.Cryptography;
using System.Text;
using System.Windows.Controls;
using Shorekeeper.Core;

namespace Shorekeeper.Manager;

public sealed class SyncPage : UserControl
{
    public SyncPage(ManagerContext context)
    {
        var panel = new StackPanel();
        panel.Children.Add(Elements.SectionHeader(
            "手动 WebDAV 快照同步",
            "流程：先备份本地快照 → 下载其他设备 .userdb.txt 快照（自动跳过本机自身 ID）→ 调用 Rime 官方合并 → 上传本机新快照。其他设备的 YAML 配置仅暂存待审阅，不直接覆盖本机设置。"));

        var url = Elements.Editor("https://dav.jianguoyun.com/dav/");
        url.MinWidth = 320;
        panel.Children.Add(new SettingRow(
            title: "WebDAV 服务器地址（仅限 HTTPS）",
            subtitle: "支持坚果云或自建 HTTPS WebDAV 服务目录。",
            control: url,
            icon: "\uE774"));

        var user = Elements.Editor();
        user.MinWidth = 260;
        panel.Children.Add(new SettingRow(
            title: "登录账号",
            subtitle: "WebDAV 账户名或邮箱。",
            control: user,
            icon: "\uE77B"));

        var password = new PasswordBox
        {
            MinWidth = 260,
            MinHeight = 34,
            Padding = new(10, 5, 10, 5)
        };
        panel.Children.Add(new SettingRow(
            title: "应用专用密码",
            subtitle: "已保存在系统凭据管理器时可留空直接读取；认证通过后才会更新保存的凭据。",
            control: password,
            icon: "\uE72E"));

        var remember = Elements.Toggle(true);
        panel.Children.Add(new SettingRow(
            title: "在 Windows 凭据管理器中记住应用密码",
            subtitle: "仅在远端认证与同步成功后写入本机当前用户凭据库，绝不明文落盘到 YAML 或 JSON。",
            control: remember,
            icon: "\uE72E"));

        var syncBtn = Elements.Button("连接并执行同步", async () => await context.Run(this, async () =>
        {
            var runner = context.InstalledRunner();
            var endpoint = new Uri(url.Text.Trim());
            string account = user.Text.Trim();
            string target = "ShorekeeperWebDAV:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint.AbsoluteUri + "\n" + account)));
            string secret = string.IsNullOrEmpty(password.Password) ? CredentialStore.Read(target) ?? "" : password.Password;
            if (secret.Length == 0) throw new InvalidOperationException("请输入应用密码。");

            using var dav = new HttpWebDav(endpoint, account, secret);
            password.Clear();
            context.Report("正在备份本地快照、下载跨设备快照并执行 Rime 合并…");
            var result = await new SnapshotSync(dav, runner).Run(context.Root, context.OperationToken);
            if (remember.IsChecked == true) CredentialStore.Save(target, account, secret);
            context.Report($"同步已完成：下载 {result.Downloaded} 份，上传 {result.Uploaded} 份。跨端待审阅配置：{result.IncomingConfigDirectory}");
        }), accent: true, icon: "\uE895");
        syncBtn.Margin = new(0);

        panel.Children.Add(new SettingRow(
            title: "立即同步词频快照",
            subtitle: "仅按需手动运行，不驻留任何后台联网进程。",
            control: syncBtn,
            icon: "\uE895"));

        Content = Elements.Scroll(panel);
    }
}
