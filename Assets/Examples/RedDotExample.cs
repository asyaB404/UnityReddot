// 2026-12-29 Codex：演示按邮件 ID 聚合未读和附件两种来源。
using UnityEngine;

internal static class RedDotExample
{
    private const string Inbox = "Inbox";
    private const string FirstMessage = Inbox + "/101";
    private const string SecondMessage = Inbox + "/102";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Initialize()
    {
        RedDotDataMgr manager = RedDotDataMgr.Inst;
        manager.Set(FirstMessage, true, "Unread");
        manager.Set(FirstMessage, true, "Unread");
        manager.Set(FirstMessage, true, "Attachment");
        manager.Set(SecondMessage, true, "Unread");
        Debug.Assert(manager.GetNotificationCount(Inbox) == 3);
        manager.Set(FirstMessage, false, "Unread");
        Debug.Assert(manager.IsVisible(FirstMessage) && manager.GetNotificationCount(Inbox) == 2);
    }
}
