namespace ExHyperV.Models;

/// <summary>成功读取的安全设置视图，读取失败由外层 ApiResponse 表示。</summary>
/// <param name="SecureBootEnabled">安全启动是否启用。</param>
/// <param name="SecureBootTemplateId">当前安全启动模板 GUID 字符串。</param>
/// <param name="TpmEnabled">虚拟 TPM 是否启用。</param>
/// <param name="EncryptEnabled">保存状态及迁移流量加密是否启用。</param>
/// <param name="Shielded">ShieldingRequested 配置标记，表示请求屏蔽保护；不证明来宾已通过证明或保护已生效。</param>
public readonly record struct VmSecurityInfo(bool SecureBootEnabled, string SecureBootTemplateId, bool TpmEnabled, bool EncryptEnabled, bool Shielded);
