// 2026-12-29 Codex：按路径绑定红点，可选显示数量。
using UnityEngine;
using UnityEngine.UI;

/// <summary>按路径控制当前对象的显隐与数量。</summary>
public class RegisterRedDot : MonoBehaviour
{
    [SerializeField] private string _path;
    [SerializeField] private Text _countText = null;
    private string _registeredPath;
    private int _lastCount = -1;

    /// <summary>当前绑定的路径，未绑定时为空。</summary>
    public string Path => _registeredPath ?? string.Empty;

    private void OnEnable() => Refresh();
    private void OnDestroy() => Unbind();

    /// <summary>切换路径，传空字符串解除绑定并隐藏。</summary>
    /// <design>保存目标路径供重新启用时复用，无动态加载；校验耗时与路径长度成正比。</design>
    public void SetRedDot(string path)
    {
        _path = path;
        Refresh();
    }

    /// <summary>按当前路径重新注册并同步显示。</summary>
    /// <design>注册可能触发 OnEnable，先记录路径；依赖管理器按对象去重，无动态加载。</design>
    public void Refresh()
    {
        RedDotDataMgr manager = RedDotDataMgr.Inst;
        if (!manager.IsValidString(_path))
        {
            Unbind();
            gameObject.SetActive(false);
            return;
        }

        if (_registeredPath != _path)
        {
            Unbind();
            _registeredPath = _path;
        }

        manager.RegisterObject(_registeredPath, gameObject);
        gameObject.SetActive(manager.IsVisible(_registeredPath));
        _lastCount = -1;
        RefreshCount();
    }

    private void Unbind()
    {
        if (_registeredPath == null)
            return;

        RedDotDataMgr.Inst.RemoveObject(_registeredPath, gameObject);
        _registeredPath = null;
    }

    private void Update() => RefreshCount();

    private void RefreshCount()
    {
        if (_countText == null || _registeredPath == null)
            return;

        int count = RedDotDataMgr.Inst.GetNotificationCount(_registeredPath);
        if (count == _lastCount)
            return;

        _lastCount = count;
        _countText.text = count.ToString();
    }
}
