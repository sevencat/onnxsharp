using OnnxSharp.Ocr.PaddleOCR;

namespace OnnxSharp.Ocr.BusinessLicense;

/// <summary>
/// 营业执照识别的参数。<see cref="Ocr"/> 默认针对整张执照照片调过：
/// 检测最长边放大到 1920、框外扩压到 0.4 —— 执照上的「经营范围」字号小、行距紧，
/// 默认的 1.6 会把相邻行一起框进识别裁剪区。
/// </summary>
public sealed class BusinessLicenseOptions
{
    /// <summary>底层 PaddleOCR 流水线参数。</summary>
    public PaddleOcrOptions Ocr { get; set; } = new()
    {
        DetLimitSide = 1920,
        UnclipRatio = 0.4f,
    };
}

/// <summary>
/// 一张营业执照的识别结果。所有字段取自 OCR 文本；没有出现的字段为 <c>null</c>。
/// <para>
/// 个体工商户用 <see cref="Operator"/> / <see cref="CompositionForm"/> /
/// <see cref="RegistrationDate"/> / <see cref="BusinessPremises"/>，
/// 公司用 <see cref="LegalRepresentative"/> / <see cref="RegisteredCapital"/> /
/// <see cref="EstablishmentDate"/> / <see cref="Address"/>，两套字段都保留原样。
/// </para>
/// </summary>
public sealed class BusinessLicenseResult
{
    /// <summary>统一社会信用代码（18 位，已按 GB 32100 校验位做同形字纠正；旧版执照可能没有）。</summary>
    public string? UnifiedSocialCreditCode { get; init; }

    /// <summary>注册号（旧版 15 位工商注册号；新版执照一般只有统一社会信用代码）。</summary>
    public string? RegistrationNumber { get; init; }

    /// <summary>名称（别名：企业名称 / 字号名称 / 商户名称）。</summary>
    public string? Name { get; init; }

    /// <summary>类型（类型 / 公司类型 / 企业类型；如个体工商户 / 有限责任公司(自然人独资) …）。</summary>
    public string? Type { get; init; }

    /// <summary>法定代表人（别名：法定代表人 / 法人代表 / 负责人）。</summary>
    public string? LegalRepresentative { get; init; }

    /// <summary>经营者（个体工商户）。</summary>
    public string? Operator { get; init; }

    /// <summary>投资人（个人独资企业，旧版执照）。</summary>
    public string? Investor { get; init; }

    /// <summary>执行事务合伙人（合伙企业，旧版执照）。</summary>
    public string? ExecutivePartner { get; init; }

    /// <summary>组成形式（个体工商户，例如「个人经营」）。</summary>
    public string? CompositionForm { get; init; }

    /// <summary>注册资本 / 出资额 / 注册资金 / 资金数额。</summary>
    public string? RegisteredCapital { get; init; }

    /// <summary>实收资本（旧版执照）。</summary>
    public string? PaidInCapital { get; init; }

    /// <summary>成立日期（公司）。</summary>
    public string? EstablishmentDate { get; init; }

    /// <summary>注册日期（个体工商户）。</summary>
    public string? RegistrationDate { get; init; }

    /// <summary>营业期限（有则填）。</summary>
    public string? BusinessTerm { get; init; }

    /// <summary>住所（公司）。</summary>
    public string? Address { get; init; }

    /// <summary>经营场所（个体工商户）。</summary>
    public string? BusinessPremises { get; init; }

    /// <summary>经营范围（多行已按阅读顺序拼接）。</summary>
    public string? BusinessScope { get; init; }

    /// <summary>登记机关（执照上通常只有红色印章，OCR 能读到文字时才有值）。</summary>
    public string? RegistrationAuthority { get; init; }

    /// <summary>执照发放日期（执照底部、登记机关旁边的日期）。</summary>
    public string? IssueDate { get; init; }

    /// <summary>正本 / 副本；执照上没印时为 <c>null</c>。</summary>
    public string? CopyType { get; init; }

    /// <summary>法定代表人 / 执行事务合伙人 / 投资人 / 经营者的统一入口。</summary>
    public string? Representative => LegalRepresentative ?? ExecutivePartner ?? Investor ?? Operator;

    /// <summary>住所 / 经营场所的统一入口。</summary>
    public string? Premises => Address ?? BusinessPremises;

    /// <summary>是否至少识别出一个字段。</summary>
    public bool HasAnyField =>
        UnifiedSocialCreditCode is not null || RegistrationNumber is not null || Name is not null || Type is not null ||
        Representative is not null || RegisteredCapital is not null || BusinessScope is not null || Premises is not null;

    /// <summary>本次识别拿到的原始 OCR 文本行（坐标在源图像素空间）。</summary>
    public IReadOnlyList<OcrLine> Lines { get; init; } = Array.Empty<OcrLine>();
}
