using BioKeyReset.Services;

namespace BioKeyReset.Diagnostics;

internal static class WbdiTests
{
    internal static void Run(Action<string, bool> check)
    {
        var wire = new Wire();
        var sensor = new WbdiSensor(IntPtr.Zero, (_, _) => { }, wire);
        check("WBDI version and initial OFF", sensor.Read() == new WbdiReading("1.0", true, false));
        check("WBDI ON verified", sensor.SetIndicator(true).Enabled == true && wire.Writes == 1);
        check("WBDI no redundant write", sensor.SetIndicator(true).Enabled == true && wire.Writes == 1);
        check("WBDI OFF verified", sensor.SetIndicator(false).Enabled == false && wire.Writes == 2);
        wire.IgnoreSet = true;
        check("WBDI readback wins", sensor.SetIndicator(true).Enabled == false && wire.Writes == 3);
        wire.FailSet = true;
        check("WBDI rejects failed SET payload", sensor.SetIndicator(true).Enabled == null);
        wire.FailSet = false;
        wire.Supported = false;
        check("WBDI unsupported sensor", sensor.SetIndicator(true) == new WbdiReading("1.0", false) && wire.Writes == 4);
        wire.Supported = true;
        wire.Status = 3;
        check("WBDI unknown mode never written", sensor.SetIndicator(true).Enabled == null && wire.Writes == 4);
        wire.Status = 2;
        wire.Short = true;
        check("WBDI invalid response size", sensor.SetIndicator(true).Enabled == null && wire.Writes == 4);
        wire.Short = false;
        wire.FailGet = true;
        check("WBDI failed GET is not OFF", sensor.SetIndicator(true).Enabled == null && wire.Writes == 4);
    }

    private sealed unsafe class Wire : SynapticsIoctlService.IDeviceIo
    {
        internal int Writes;
        internal bool IgnoreSet, FailSet, FailGet, Short;
        internal bool Supported = true;
        internal uint Status = 2;
        public bool Start(IntPtr device, uint code, byte* input, uint inputSize, byte* buffer, uint size,
            out uint bytes, ref NativeOverlapped request)
        {
            uint* data = (uint*)buffer;
            if (code != 0x440024 && (input != null || inputSize != 0)) throw new InvalidOperationException();
            switch (code)
            {
                case 0x440004 when size >= 1580:
                    data[2] = 1;
                    data[4] = 8;
                    data[6] = Supported ? 0x5Fu : 0x1Fu;
                    bytes = 1580;
                    break;
                case 0x440020 when Supported && size == 12:
                    data[1] = FailGet ? 0x80004005u : 0;
                    data[2] = Status;
                    bytes = 12;
                    break;
                case 0x440024 when Supported && size == 8 && inputSize == 8:
                    var payload = (uint*)input;
                    if (payload[0] != 8 || payload[1] is not (1 or 2)) throw new InvalidOperationException();
                    Writes++;
                    if (FailSet) data[1] = 0x80004005u;
                    else if (!IgnoreSet) Status = payload[1];
                    bytes = 8;
                    break;
                default: throw new InvalidOperationException($"Unexpected IOCTL {code:X}");
            }
            data[0] = Short && code == 0x440020 ? 4 : bytes;
            return true;
        }

        public uint Wait(IntPtr signal, uint timeout) => throw new NotSupportedException();
        public void Cancel(IntPtr device, ref NativeOverlapped request) => throw new NotSupportedException();
        public bool Complete(IntPtr device, ref NativeOverlapped request, out uint bytes, bool wait) =>
            throw new NotSupportedException();
    }
}
