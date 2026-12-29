using OnnxSharp.Ocr.PaddleOCR;

namespace OnnxSharp.Ocr.BusinessLicense;

/// <summary>
/// 「一张营业执照进、结构化字段出」的门面：内部走 <see cref="PaddleOcrPipeline"/>
/// （DB 检测 → 可选方向分类 → CTC 识别），再按执照版式把 OCR 文本行拼成字段。
/// <para>
/// <b>用法</b>：
/// <code>
/// var model = PaddleOcrModel.FromFiles("det.onnx", "rec.onnx", "dict.txt", "cls.onnx");
/// var recognizer = new BusinessLicenseRecognizer(model);
/// BusinessLicenseResult license = recognizer.Recognize(rgb, width, height, OcrPixelFormat.Rgb24);
/// Console.WriteLine(license.Name);
/// Console.WriteLine(license.UnifiedSocialCreditCode);
/// Console.WriteLine(license.BusinessScope);
/// </code>
/// </para>
/// <para>
/// 版式解析不依赖固定坐标：先按左右栏拆分文本行、把同一行的标签碎片（如「名」+「称…」、
/// 「住」+「所…」）拼回去，再按字段标签取右侧/下方续行。字段标签允许 1 个同形字误差
/// （OCR 常把「经营范围」认成「经营范国」、「成立日期」认成「成文日期」）。
/// </para>
/// <para>不做线程安全：一个实例串行使用；多线程请各自持有一个实例。</para>
/// </summary>
public sealed class BusinessLicenseRecognizer
{
    private readonly PaddleOcrPipeline _pipeline;

    public BusinessLicenseRecognizer(PaddleOcrModel model, BusinessLicenseOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        Options = options ?? new BusinessLicenseOptions();
        if (Options.Ocr is null)
            throw new ArgumentException("BusinessLicenseOptions.Ocr must not be null", nameof(options));
        _pipeline = new PaddleOcrPipeline(model, Options.Ocr);
    }

    /// <summary>识别参数。</summary>
    public BusinessLicenseOptions Options { get; }

    /// <summary>底层 OCR 流水线（需要额外调 OCR 参数或看耗时时用）。</summary>
    public PaddleOcrPipeline Pipeline => _pipeline;

    /// <summary>
    /// 识别一张营业执照：<paramref name="pixels"/> 是交错像素，坐标原点在左上角，
    /// 返回字段位于<b>源图像素</b>空间的结果。
    /// </summary>
    public BusinessLicenseResult Recognize(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        OcrPixelFormat format = OcrPixelFormat.Bgr24,
        int rowStride = 0)
    {
        IReadOnlyList<OcrLine> lines = _pipeline.Run(pixels, width, height, format, rowStride);
        return Parse(lines, width, height);
    }

    /// <summary>
    /// 把已有的 OCR 文本行按营业执照版式解析成字段（不跑模型，便于测试或复用别的 OCR）。
    /// </summary>
    public static BusinessLicenseResult Parse(IReadOnlyList<OcrLine> lines, int imageWidth, int imageHeight)
        => BusinessLicenseParser.Parse(lines, imageWidth, imageHeight);
}
