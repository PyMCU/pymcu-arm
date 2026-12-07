using FluentAssertions;
using NUnit.Framework;
using RP2040.TestKit.Boards;
using RP2040.TestKit.Extensions;

namespace PyMCU.IntegrationTests.Tests.RP2040;

/// <summary>
/// A LoadIndirect/StoreIndirect carries no alignment guarantee, so a 32-bit access
/// through a ptr[uint32] at an odd address must not be an aligned word access
/// (Cortex-M0+ has no unaligned word access). The backend emits it with `align 1`.
/// </summary>
[TestFixture]
public class UnalignedIndirectAccessTests
{
    [Test]
    public void Uint32ReadAndWriteAtOddAddress_MatchCPython()
    {
        // 8 bytes of SRAM far from .bss and the stack; w sits at an odd address.
        var src =

            "from pymcu.types import ptr, uint8, uint32\n" +
            "b0: ptr[uint8] = ptr(0x20020000)\n" +
            "b1: ptr[uint8] = ptr(0x20020001)\n" +
            "b2: ptr[uint8] = ptr(0x20020002)\n" +
            "b3: ptr[uint8] = ptr(0x20020003)\n" +
            "b4: ptr[uint8] = ptr(0x20020004)\n" +
            "w: ptr[uint32] = ptr(0x20020001)\n" +
            "b0.value = 1\n" +
            "b1.value = 2\n" +
            "b2.value = 3\n" +
            "b3.value = 4\n" +
            "b4.value = 5\n" +
            "x = w.value\n" +
            "print(x)\n" +
            "w.value = 0x11223344\n" +
            "print(b1.value, b2.value, b3.value, b4.value, b0.value)\n" +
            "print(\"END\")\n" +
            "while True:\n" +
            "    pass\n";
        var firmware = PymcuCompiler.BuildSourceRp2040(src);

        using var pico = new PicoSimulation(withUsbCdc: false);
        pico.LoadFlash(firmware);
        pico.RunUntilOutput(pico.Uart0, "END", timeoutMs: 20_000)
            .Should().BeTrue();

        var sb = new System.Text.StringBuilder();
        foreach (var b in pico.Uart0.Bytes) sb.Append((char)b);
        // 0x05040302 = 84148994; then bytes 0x44 0x33 0x22 0x11 at offsets 1..4, b[0] untouched.
        sb.ToString().Should().Be("84148994\n68 51 34 17 1\nEND\n");

        // The emulator tolerates an unaligned word access, silicon does not: the IR must
        // not claim the natural alignment for an odd constant address.
        var ll = File.ReadAllText(Path.Combine(PymcuCompiler.SourceDir(src), "dist", "debug", "firmware.opt.ll"));
        ll.Should().MatchRegex(@"volatile i32.*inttoptr \(i32 537001985 to ptr\), align 1");
    }

    [Test]
    public void Uint32ReadAndWriteThroughRuntimePointerAtOddAddress_MatchCPython()
    {
        // The address is only known at run time (scratch byte g0 boots to 0), so this
        // goes through LoadIndirect/StoreIndirect rather than a constant MemoryAddress.
        var src =

            "from pymcu.types import ptr, uint8, uint32\n" +
            "GPIOR0: ptr[uint8] = ptr(" + Rp2040Scratch.GPIOR0Address + ")\n" +
            "g0 = GPIOR0.value\n" +
            "b0: ptr[uint8] = ptr(0x20020000)\n" +
            "b1: ptr[uint8] = ptr(0x20020001)\n" +
            "b2: ptr[uint8] = ptr(0x20020002)\n" +
            "b3: ptr[uint8] = ptr(0x20020003)\n" +
            "b4: ptr[uint8] = ptr(0x20020004)\n" +
            "w: ptr[uint32] = ptr(0x20020001 + g0)\n" +
            "b0.value = 1\n" +
            "b1.value = 2\n" +
            "b2.value = 3\n" +
            "b3.value = 4\n" +
            "b4.value = 5\n" +
            "x = w.value\n" +
            "print(x)\n" +
            "w.value = 0x11223344\n" +
            "print(b1.value, b2.value, b3.value, b4.value, b0.value)\n" +
            "print(\"END\")\n" +
            "while True:\n" +
            "    pass\n";
        var firmware = PymcuCompiler.BuildSourceRp2040(src);

        using var pico = new PicoSimulation(withUsbCdc: false);
        pico.LoadFlash(firmware);
        pico.RunUntilOutput(pico.Uart0, "END", timeoutMs: 20_000)
            .Should().BeTrue();

        var sb = new System.Text.StringBuilder();
        foreach (var b in pico.Uart0.Bytes) sb.Append((char)b);
        sb.ToString().Should().Be("84148994\n68 51 34 17 1\nEND\n");

        var ll = File.ReadAllText(Path.Combine(PymcuCompiler.SourceDir(src), "dist", "debug", "firmware.opt.ll"));
        ll.Should().MatchRegex(@"volatile i32.*ptr %\w+, align 1");
    }

    [Test]
    public void SlotWiderThanItsFirstUse_IsAllocatedAtTheWidestAccess()
    {
        // Oracle probe 976: the Optional payload is loaded as an i32 into a temp that is
        // also read as a u8. The slot was allocated at the narrow type, the i32 store
        // overran it and LLVM folded the read to 0 (CPython prints 6).
        var firmware = PymcuCompiler.BuildSourceRp2040(
            "from pymcu.types import uint8\n" +
            "class P:\n" +
            "    def __init__(self, v: uint8):\n" +
            "        self.v = v\n" +
            "        self.f = None\n" +
            "    def set(self, x: uint8):\n" +
            "        self.f = x\n" +
            "a = P(1)\n" +
            "b = P(2)\n" +
            "objs = [a, b]\n" +
            "objs[0].set(6)\n" +
            "print(a.f)\n" +
            "print('END')\n" +
            "while True:\n" +
            "    pass\n");

        using var pico = new PicoSimulation(withUsbCdc: false);
        pico.LoadFlash(firmware);
        pico.RunUntilOutput(pico.Uart0, "END", timeoutMs: 20_000)
            .Should().BeTrue();

        var sb = new System.Text.StringBuilder();
        foreach (var b in pico.Uart0.Bytes) sb.Append((char)b);
        sb.ToString().Should().Be("6\nEND\n");
    }
}
