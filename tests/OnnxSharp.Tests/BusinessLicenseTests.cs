using ImageFacade;
using ImageFacade.Backends;
using ImageFacade.SdcbSimdCodecs;
using OnnxSharp.Ocr.BusinessLicense;
using OnnxSharp.Ocr.PaddleOCR;

namespace OnnxSharp.Tests;

/// <summary>
/// 营业执照识别：版式解析（无模型）与两张真实执照图（模型/图片在本地时）的端到端用例。
/// 图片目录查找顺序：环境变量 <c>ONNXSHARP_BUSINESS_LICENSE_IMAGES</c> → 仓库 <c>tmppic/营业执照</c>。
/// </summary>
internal static class BusinessLicenseTests
{
    public static IEnumerable<TestCase> Cases()
    {
        yield return new("business-license: parser merges split labels and repairs credit code", ParserHandlesLayout);
        yield return new("business-license: parser stops continuation at noise rows", ParserStopsContinuation);
        yield return new("business-license: parser handles old-format license labels", ParserHandlesOldFormat);
        yield return new("business-license: recognizes both sample licenses", RecognizesSamples);
    }

    private static void ParserHandlesLayout()
    {
        var lines = new List<OcrLine>
        {
            Line("统一社会信用代码", 50, 60, 180, 20),
            // 5 被认成 S：校验位能把 S 修回 5
            Line("91330185MAK83GYYSE", 50, 90, 220, 20),

            Line("名", 50, 150, 20, 26),
            Line("称 测试科技有限公司", 120, 149, 220, 26),

            Line("类", 50, 195, 20, 26),
            Line("型 有限责任公司(自然人独资", 120, 194, 260, 26),

            // 成立日期 被认成 成文日期（1 个同形字误差）
            Line("成文日期", 600, 150, 100, 22),
            Line("2026年02月04日", 710, 150, 150, 22),

            Line("住", 600, 205, 20, 24),
            Line("所", 630, 205, 20, 24),
            Line("浙江省杭州市测试路 1 号", 660, 205, 300, 24),
            Line("2 幢 3 层", 670, 235, 120, 22),

            // 经营范围 被认成 经营范国
            Line("经营范国一般项目：软件开发", 50, 280, 280, 22),
            Line("技术服务。", 140, 312, 120, 22),

            Line("登记机关", 600, 500, 100, 22),
            Line("2026", 700, 540, 50, 22),
            Line("年12月14日", 760, 536, 120, 26),
        };

        BusinessLicenseResult result = BusinessLicenseRecognizer.Parse(lines, 1000, 600);

        Assert.Equal("91330185MAK83GYY5E", result.UnifiedSocialCreditCode, "credit code");
        Assert.Equal("测试科技有限公司", result.Name, "name");
        Assert.Equal("有限责任公司(自然人独资)", result.Type, "type");
        Assert.Equal("2026年02月04日", result.EstablishmentDate, "establishment date");
        Assert.Equal("浙江省杭州市测试路1号2幢3层", result.Address, "address");
        Assert.Equal("一般项目：软件开发技术服务。", result.BusinessScope, "business scope");
        Assert.Equal("2026年12月14日", result.IssueDate, "issue date");
        Assert.True(result.HasAnyField, "has fields");
        Assert.Equal(17, result.Lines.Count, "raw lines kept");
    }

    private static void ParserStopsContinuation()
    {
        var lines = new List<OcrLine>
        {
            Line("住", 600, 100, 20, 24),
            Line("所", 630, 100, 20, 24),
            Line("浙江省杭州市测试路", 660, 100, 300, 24),
            Line("1 号", 670, 130, 60, 22),
            // 下方高噪声框（水印/印章）不能被拼进地址
            Line("噪声大字块", 650, 190, 200, 150),
            Line("2026年12月14日", 700, 360, 160, 24),
            Line("经营范围一般项目：软件开发", 50, 200, 280, 22),
            Line("噪声", 50, 420, 100, 60),
        };

        BusinessLicenseResult result = BusinessLicenseRecognizer.Parse(lines, 1000, 600);

        Assert.Equal("浙江省杭州市测试路1号", result.Address, "address");
        Assert.Equal("一般项目：软件开发", result.BusinessScope, "scope");
        Assert.Equal("2026年12月14日", result.IssueDate, "issue date");
    }

    private static void ParserHandlesOldFormat()
    {
        // 旧版执照：注册号 + 字号名称 / 经营者姓名 / 企业类型 / 出资额 + 同一行并排的注册资本/实收资本 +
        // 分段经营范围 + 用短横线写的发照日期
        var lines = new List<OcrLine>
        {
            Line("注册号", 60, 50, 60, 22),
            Line("330100000012345", 130, 50, 180, 22),

            Line("字号名称：杭州老字号食品店", 60, 90, 300, 24),
            Line("经营者姓名 张三", 60, 130, 200, 24),
            Line("组成形式 个人经营", 60, 170, 220, 24),
            Line("企业类型 个人独资企业", 60, 210, 260, 24),

            Line("注册资本 10 万元整", 60, 250, 240, 24),
            Line("实收资本 10 万元整", 400, 250, 220, 24),

            Line("经营场所 杭州市上城区老街 1 号", 60, 290, 320, 24),
            Line("经营范围 零售：预包装食品。", 60, 330, 300, 24),
            Line("许可经营项目：卷烟零售。", 150, 365, 240, 24),
            Line("一般经营项目：日用百货销售。", 150, 400, 260, 24),
            Line("发照日期 2010-05-06", 60, 480, 240, 24),
        };

        BusinessLicenseResult result = BusinessLicenseRecognizer.Parse(lines, 1000, 600);

        Assert.Equal("330100000012345", result.RegistrationNumber, "registration number");
        Assert.True(result.UnifiedSocialCreditCode is null, "old license has no credit code");
        Assert.Equal("杭州老字号食品店", result.Name, "name alias");
        Assert.Equal("张三", result.Operator, "operator name alias");
        Assert.Equal("张三", result.Representative, "representative fallback");
        Assert.Equal("个人独资企业", result.Type, "type");
        Assert.Equal("个人经营", result.CompositionForm, "composition");
        Assert.Equal("10万元整", result.RegisteredCapital, "registered capital");
        Assert.Equal("10万元整", result.PaidInCapital, "paid-in capital");
        Assert.Equal("杭州市上城区老街1号", result.BusinessPremises, "business premises");
        Assert.Equal("2010年05月06日", result.IssueDate, "issue date with dashes");
        Assert.True(result.BusinessScope?.Contains("预包装食品", StringComparison.Ordinal) == true,
            $"scope: {result.BusinessScope}");
        Assert.True(result.BusinessScope?.Contains("卷烟零售", StringComparison.Ordinal) == true,
            $"scope: {result.BusinessScope}");
        Assert.True(result.BusinessScope?.Contains("日用百货销售", StringComparison.Ordinal) == true,
            $"scope: {result.BusinessScope}");
    }

    private static void RecognizesSamples()
    {
        string? modelDirectory = ModelDirectory();
        if (modelDirectory is null)
            throw new TestSkipException("OCR models not found (run tools/scripts/extract_ocr_models.ps1)");

        string? imageDirectory = ImageDirectory();
        if (imageDirectory is null)
            throw new TestSkipException("business-license sample images not found");

        string[] imagePaths = Directory.GetFiles(imageDirectory, "*.png").OrderBy(p => p, StringComparer.Ordinal).ToArray();
        if (imagePaths.Length < 2)
            throw new TestSkipException($"need 2 license images under {imageDirectory}, found {imagePaths.Length}");

        string? clsPath = Path.Combine(modelDirectory, "cls.onnx");
        var model = PaddleOcrModel.FromFiles(
            Path.Combine(modelDirectory, "det.onnx"),
            Path.Combine(modelDirectory, "rec.onnx"),
            Path.Combine(modelDirectory, "dict.txt"),
            File.Exists(clsPath) ? clsPath : null);

        var recognizer = new BusinessLicenseRecognizer(model);
        using var engine = new ImageEngine(new SoftwareBackend());

        var results = new List<BusinessLicenseResult>();
        foreach (string path in imagePaths)
        {
            using FacadeImage image = engine.Load(path);
            byte[] pixels = image.CopyPixels(PixelFormat.Rgb24);
            results.Add(recognizer.Recognize(pixels, image.Width, image.Height, OcrPixelFormat.Rgb24));
        }

        BusinessLicenseResult? individual = results.FirstOrDefault(r => r.Operator is not null);
        BusinessLicenseResult? company = results.FirstOrDefault(r => r.LegalRepresentative is not null);
        if (individual is null || company is null)
            throw new TestFailureException("expected one individual license and one company license");

        // 个体工商户
        Assert.Equal("92330185MA2BKUJD9U", individual.UnifiedSocialCreditCode, "individual credit code");
        Assert.Equal("杭州临安越山土烧酒商行（个体工商户）", individual.Name, "individual name");
        Assert.Equal("个体工商户", individual.Type, "individual type");
        Assert.Equal("丁丽芳", individual.Operator, "operator");
        Assert.Equal("个人经营", individual.CompositionForm, "composition form");
        Assert.Equal("2009年11月26日", individual.RegistrationDate, "registration date");
        Assert.Equal("浙江省杭州市临安区锦南街道锦天路1187号", individual.BusinessPremises, "business premises");
        Assert.Equal("2026年12月14日", individual.IssueDate, "individual issue date");
        Assert.True(individual.BusinessScope?.Contains("小食杂", StringComparison.Ordinal) == true,
            $"scope should contain 小食杂: {individual.BusinessScope}");
        Assert.True(individual.BusinessScope?.Contains("烟草制品零售", StringComparison.Ordinal) == true,
            $"scope should contain 烟草制品零售: {individual.BusinessScope}");
        Assert.True(individual.BusinessScope?.Contains("国家企业信用", StringComparison.Ordinal) != true,
            "scope must not swallow the footer");

        // 有限责任公司（副本）
        Assert.Equal("91330185MAK83GYY5E", company.UnifiedSocialCreditCode, "company credit code");
        Assert.Equal("杭州磐途汽车科技有限公司", company.Name, "company name");
        Assert.Equal("有限责任公司(自然人独资)", company.Type, "company type");
        Assert.Equal("张展", company.LegalRepresentative, "legal representative");
        Assert.Equal("伍拾万元整", company.RegisteredCapital, "registered capital");
        Assert.Equal("2026年02月04日", company.EstablishmentDate, "establishment date");
        Assert.Equal("浙江省杭州市临安区青山湖街道科技大道2500号1幢1层101-2室", company.Address, "address");
        Assert.Equal("2026年02月04日", company.IssueDate, "company issue date");
        Assert.Equal("副本", company.CopyType, "copy type");
        Assert.True(company.BusinessScope?.Contains("新兴能源技术研发", StringComparison.Ordinal) == true,
            $"scope should contain 新兴能源技术研发: {company.BusinessScope}");
        Assert.True(company.BusinessScope?.Contains("音响设备销售", StringComparison.Ordinal) == true,
            $"scope should contain 音响设备销售: {company.BusinessScope}");
        Assert.True(company.BusinessScope?.Contains("依法自主开展经营活动", StringComparison.Ordinal) == true,
            $"scope should contain 依法自主开展经营活动: {company.BusinessScope}");

        Console.WriteLine(
            $"        individual: {individual.Name} / {individual.UnifiedSocialCreditCode} / {individual.BusinessScope?.Length ?? 0} scope chars");
        Console.WriteLine(
            $"        company   : {company.Name} / {company.UnifiedSocialCreditCode} / {company.BusinessScope?.Length ?? 0} scope chars");
    }

    private static OcrLine Line(string text, float x, float y, float width, float height)
        => new(text, 0.99f, x, y, width, height);

    private static string? ModelDirectory()
    {
        string? environment = Environment.GetEnvironmentVariable("ONNXSHARP_OCR_MODELS");
        if (!string.IsNullOrEmpty(environment) && File.Exists(Path.Combine(environment, "det.onnx")))
            return environment;

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "OnnxSharp.slnx")))
                continue;

            string candidate = Path.Combine(dir.FullName, ".tmp", "ocr-models");
            return File.Exists(Path.Combine(candidate, "det.onnx")) ? candidate : null;
        }

        return null;
    }

    private static string? ImageDirectory()
    {
        string? environment = Environment.GetEnvironmentVariable("ONNXSHARP_BUSINESS_LICENSE_IMAGES");
        if (!string.IsNullOrEmpty(environment) && Directory.Exists(environment))
            return environment;

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "OnnxSharp.slnx")))
                continue;

            string candidate = Path.Combine(dir.FullName, "tmppic", "营业执照");
            return Directory.Exists(candidate) ? candidate : null;
        }

        return null;
    }
}
