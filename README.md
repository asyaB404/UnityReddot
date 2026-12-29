# UnityRedDot

Unity 2022.3.62f3 红点示例工程。直接使用路径，支持多来源去重、父子计数聚合、对象绑定和编辑器可视化。

下载仓库后双击 [红点动画](docs/红点动画.html)，在浏览器中逐步演示两封邮件的计数、绑定和显隐，附 16 个面试追问。可离线使用，无需启动 Unity。页面模拟教学场景，不读取游戏数据。

## 运行

1. 在 Unity Hub 添加仓库根目录，等待首次导入完成。无需预制体或指定场景。
2. 在空场景进入 Play，打开 `Tools > Red Dot > Visualizer`。
3. 查看 `Inbox`：总计 2，`Inbox/101` 保留附件提示，`Inbox/102` 保留未读提示。选择节点可以查看来源和绑定对象。

示例入口为 `Assets/Examples/RedDotExample.cs`。在激活的红点对象上挂载 `RegisterRedDot`，在 Inspector 的 `Path` 填 `Inbox`。需要数字时将 Legacy Text 拖到 `Count Text`，只显示图标时留空。

## 接入

只复制 `Assets/RedDot` 到启用了 UGUI 和 Animation 模块的工程。路径无需预注册：

```csharp
string path = $"Inbox/{messageId}";
RedDotDataMgr.Inst.Set(path, true, "Unread");
badge.SetRedDot(path);
RedDotDataMgr.Inst.Set(path, false, "Unread");
badge.SetRedDot(string.Empty);
```

`badge` 是 `RegisterRedDot` 引用。可以先写状态再绑定。列表复用时重新绑定；传空字符串解除绑定并隐藏。控件控制自身激活状态，避免挂在需要持续运行的业务对象上。

## 注意事项

- 仅在 Unity 主线程使用。路径用 `/` 分隔，不要以 `/` 开头、结尾或连续使用。节点在运行期间保留，避免用时间戳等无界参数。
- 同一路径的同一来源重复开启只计一次。父级累计的是有效来源数，不一定等于有提示的子节点数。
- `Reset()` 会清除节点和绑定，之后需重新写入状态并刷新组件。编辑器诊断代码不进入 Player。
- 首次导入后保留 Unity 生成的 `.meta` 文件并与源文件一起纳入版本控制。

## 变更记录

2026-12-29：提取节点树、通知链表、管理器、显示组件与可视化窗口，改用独立运行时配置和 UGUI，加入收件箱示例。

2026-12-29：移除配置层，写入与绑定直接使用相同路径，数字显示改由组件引用控制。
