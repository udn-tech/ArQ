using ArQ.UI.Core;

namespace ArQ.UI.Tests;

public class EngineTests
{
    [Fact]
    public void ServerArgumentsListenOnLoopbackOnly()
    {
        var args = EngineLaunch.Arguments(7861, @"C:\path\to\StabilityMatrix\Data\Models", @"C:\path\to\ArQ-UI\work\output", 36, 14);
        Assert.Equal(
        [
            "-l", "127.0.0.1", "--listen-port", "7861", "--model-dir", @"C:\path\to\StabilityMatrix\Data\Models",
            "--output-dir", @"C:\path\to\ArQ-UI\work\output", "--weight-residency-ttl", "-1",
            "--max-ram", "36", "--max-vram", "SYCL0=14",
        ], args);
        var preload = EngineLaunch.Arguments(7861, @"C:\path\to\Models", @"C:\path\to\out", 51, 14, @"C:\path\to\ArQ-UI\work\preload.json");
        Assert.Equal(["--max-ram", "51", "--max-vram", "SYCL0=14", "--arq-preload", @"C:\path\to\ArQ-UI\work\preload.json"], preload[^6..]);
        Assert.Equal("level_zero:0", EngineLaunch.Environment["ONEAPI_DEVICE_SELECTOR"]);
        Assert.Equal("0", EngineLaunch.Environment["GGML_SYCL_ENABLE_VMM"]);
    }

    [Fact]
    public void EachRuntimeHasItsServer()
    {
        Assert.Equal("sd-server.exe", EngineLaunch.ExeNameFor(QwenRuntime.Qwen25xx));
        Assert.Equal("sd-server-qwen21.exe", EngineLaunch.ExeNameFor(QwenRuntime.Qwen21));
        // Qwen-Image 2.1 leaves 1 GiB more of the VRAM to the scratch: SYCL0=13 on the B50
        Assert.Equal(14, MemoryPlan.VramLimitGiB(16653 / 1024.0));
        Assert.Equal(13, MemoryPlan.VramLimitGiB(16653 / 1024.0, QwenRuntime.Qwen21));
    }

    [Fact]
    public void StepsByKindOfModel()
    {
        Assert.Equal(StepProfile.Qwen25xx, Runtimes.Profile(QwenRuntime.Qwen25xx, "z_turbo.safetensors"));
        Assert.Equal(StepProfile.Qwen21, Runtimes.Profile(QwenRuntime.Qwen21, "qwen_image_2.1_bf16.safetensors"));
        Assert.Equal(StepProfile.Qwen21Turbo, Runtimes.Profile(QwenRuntime.Qwen21, "Qwen-Image-2.1-Turbo.safetensors"));
        Assert.Equal(StepProfile.RapidAio, Runtimes.Profile(QwenRuntime.Qwen25xx, "Qwen-Rapid-AIO-example-v23.safetensors"));
        Assert.Equal(StepProfile.Qwen25xx, Runtimes.Profile(QwenRuntime.Qwen25xx, "Qwen-Rapid-AIO-example-v11.4.safetensors"));
        Assert.Equal(4, Runtimes.DefaultSteps(Mode.Edit, StepProfile.RapidAio));
        Assert.Equal((8, 20, 25, 8), (Runtimes.DefaultSteps(Mode.Edit, StepProfile.Qwen25xx), Runtimes.DefaultSteps(Mode.T2I, StepProfile.Qwen25xx),
            Runtimes.DefaultSteps(Mode.Edit, StepProfile.Qwen21), Runtimes.DefaultSteps(Mode.T2I, StepProfile.Qwen21Turbo)));
    }

    [Fact]
    public void B50ListDevices()
    {
        // the output of scripts\list_devices.bat on a PC with one Arc Pro B50 (sd-cli --list-devices; sd-server prints the same)
        const string output = """
              GGML_SYCL_SPARSE_FA_MARGIN: 256
            Found 1 SYCL devices:
            |  |                   |                                       |       |Max    |        |Max  |Global |                     |
            |  |                   |                                       |       |compute|Max work|sub  |mem    |                     |
            |ID|        Device Type|                                   Name|Version|units  |group   |group|size   |       Driver version|
            |--|-------------------|---------------------------------------|-------|-------|--------|-----|-------|---------------------|
            | 0| [level_zero:gpu:0]|             Intel Arc Pro B50 Graphics|   20.1|    128|    1024|   32| 16653M|           1.15.37858|
            SYCL Optimization Feature:
            |ID|        Device Type|Reorder|
            |--|-------------------|-------|
            | 0| [level_zero:gpu:0]|      Y|
            SYCL0	Intel(R) Arc(TM) Pro B50 Graphics
            CPU	AMD Ryzen 9 9950X 16-Core Processor
            """;
        var gpu = EngineLaunch.ParseListDevices(output.Replace("\n", "\r\n"));
        Assert.NotNull(gpu);
        Assert.Equal("Intel(R) Arc(TM) Pro B50 Graphics", gpu.Name);
        Assert.Equal(16653 / 1024.0, gpu.VramGiB, 6);
        Assert.Equal(16, MemoryPlan.NominalGB(gpu.VramGiB));
        Assert.Equal(14, MemoryPlan.VramLimitGiB(gpu.VramGiB));
        Assert.Null(EngineLaunch.ParseListDevices("CPU\tAMD Ryzen 9\n"));
    }

    [Theory]
    [InlineData("level_zero backend failed with error: 20 (UR_RESULT_ERROR_DEVICE_LOST)", true)]
    [InlineData("UR_RESULT_ERROR_OUT_OF_DEVICE_MEMORY", false)]
    [InlineData(null, false)]
    public void DeviceLost(string? text, bool expected) => Assert.Equal(expected, EngineLaunch.IsDeviceLost(text));

    [Theory]
    [InlineData("ggml_sycl: UR_RESULT_ERROR_OUT_OF_DEVICE_MEMORY", true)]
    [InlineData("{\"code\":\"failed\",\"message\":\"Native API returns: -5 (PI_ERROR_OUT_OF_RESOURCES) out of device memory\"}", true)]
    [InlineData("file not found", false)]
    [InlineData(null, false)]
    public void OutOfDeviceMemory(string? text, bool expected) => Assert.Equal(expected, EngineLaunch.IsOutOfDeviceMemory(text));
}
