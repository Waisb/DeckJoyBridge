using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using SharpDX.DirectInput;

namespace DeckJoyBridge
{
    // Полный отчёт Xbox пересоздаётся с нуля на каждом цикле.
    public struct PadState
    {
        public ushort Buttons;
        public short LX, LY, RX, RY;
        public byte LT, RT;
    }

    public static class Mapping
    {
        public static short Stick(int raw, bool invert)
        {
            int value = Math.Max(0, Math.Min(65535, raw)) - 32768;
            if (invert) value = -value - 1;
            // У DirectInput центр может быть 32767 или 32768.
            if (Math.Abs(value) <= 1) value = 0;
            return (short)value;
        }

        public static byte Trigger(int raw)
        {
            int value = Math.Max(0, Math.Min(65535, raw));
            return (byte)((value * 255L + 32767L) / 65535L);
        }

        private static void Button(ref PadState pad, bool down, int mask)
        {
            if (down) pad.Buttons |= (ushort)mask;
        }

        public static PadState ConvertState(JoystickState input)
        {
            PadState pad = new PadState();
            pad.LX = Stick(input.X, false);
            pad.LY = Stick(input.Y, true);
            pad.RX = Stick(input.RotationX, false);
            pad.RY = Stick(input.RotationY, true);
            pad.LT = Trigger(input.Z);
            pad.RT = Trigger(input.RotationZ);

            // KeyValue 48..175 в UCR соответствует индексам кнопок 0..127.
            bool[] buttons = input.Buttons;
            Button(ref pad, buttons[0], 0x1000);  // A
            Button(ref pad, buttons[1], 0x2000);  // B
            Button(ref pad, buttons[2], 0x4000);  // X
            Button(ref pad, buttons[3], 0x8000);  // Y
            Button(ref pad, buttons[4], 0x0100);  // LB
            Button(ref pad, buttons[5], 0x0200);  // RB
            Button(ref pad, buttons[6], 0x0020);  // Back
            Button(ref pad, buttons[7], 0x0010);  // Start
            Button(ref pad, buttons[9], 0x0040);  // LS click
            Button(ref pad, buttons[10], 0x0080); // RS click

            // Исправленная крестовина из context.xml:
            // Slider 1 = горизонтальная ось, Slider 0 = вертикальная.
            // Порог 30% от центра, как в профиле UCR.
            const int threshold = 9830;
            int horizontal = input.Sliders[1] - 32768;
            int vertical = input.Sliders[0] - 32768;
            Button(ref pad, horizontal > threshold, 0x0008);  // Right
            Button(ref pad, horizontal < -threshold, 0x0004); // Left
            Button(ref pad, vertical > threshold, 0x0002);    // Down
            Button(ref pad, vertical < -threshold, 0x0001);   // Up
            return pad;
        }

        public static void SelfTest()
        {
            JoystickState raw = new JoystickState();
            raw.X = raw.Y = raw.RotationX = raw.RotationY = 32767;
            raw.Sliders[0] = raw.Sliders[1] = 32767;
            PadState idle = ConvertState(raw);
            if (idle.LT != 0 || idle.RT != 0 || idle.Buttons != 0 ||
                idle.LX != 0 || idle.LY != 0 || idle.RX != 0 || idle.RY != 0)
                throw new Exception("Neutral mapping test failed");

            raw.Z = 65535;
            raw.RotationZ = 32768;
            raw.Buttons[0] = true;
            raw.Sliders[1] = 65535;
            raw.Sliders[0] = 0;
            PadState pressed = ConvertState(raw);
            if (pressed.LT != 255 || pressed.RT != 128 || pressed.Buttons != 0x1009)
                throw new Exception("Pressed mapping test failed");

            raw.Z = raw.RotationZ = 0;
            raw.Buttons[0] = false;
            raw.Sliders[1] = raw.Sliders[0] = 32767;
            PadState released = ConvertState(raw);
            if (released.LT != 0 || released.RT != 0 || released.Buttons != 0)
                throw new Exception("Release mapping test failed");
            if (Stick(0, false) != -32768 || Stick(65535, false) != 32767 ||
                Stick(0, true) != 32767 || Stick(65535, true) != -32768)
                throw new Exception("Stick range test failed");

            // Прогоняем весь диапазон: без переполнения и скачков.
            byte last = 0;
            for (int i = 0; i <= 65535; ++i)
            {
                byte current = Trigger(i);
                if (current < last) throw new Exception("Trigger monotonicity failed");
                last = current;
            }
        }
    }

    // API проверен по метаданным DLL ViGEmClient 1.15.16.0.
    // Все семь свойств имеют публичные setter и getter.
    internal sealed class LegacyXboxReport
    {
        private readonly Type reportType;
        private readonly PropertyInfo[] fields;
        private static readonly string[] names = {
            "Buttons", "LeftThumbX", "LeftThumbY", "RightThumbX", "RightThumbY",
            "LeftTrigger", "RightTrigger"
        };

        public LegacyXboxReport(Type type)
        {
            reportType = type;
            if (reportType.GetConstructor(Type.EmptyTypes) == null)
                throw new MissingMethodException(reportType.FullName, ".ctor()");

            fields = new PropertyInfo[names.Length];
            object[] neutral = Values(new PadState());
            for (int i = 0; i < names.Length; ++i)
            {
                PropertyInfo field = reportType.GetProperty(names[i]);
                if (field == null || field.GetSetMethod() == null ||
                    field.GetGetMethod() == null || field.PropertyType != neutral[i].GetType())
                    throw new MissingMemberException(reportType.FullName, names[i]);
                fields[i] = field;
            }
        }

        private static object[] Values(PadState pad)
        {
            return new object[] { pad.Buttons, pad.LX, pad.LY, pad.RX, pad.RY, pad.LT, pad.RT };
        }

        public object Create(PadState pad)
        {
            // Отчёт всегда новый; нули записываются так же, как ненулевые значения.
            object report = Activator.CreateInstance(reportType);
            object[] values = Values(pad);
            for (int i = 0; i < fields.Length; ++i)
                fields[i].SetValue(report, values[i], null);
            return report;
        }

        private void Check(PadState expected)
        {
            object report = Create(expected);
            object[] values = Values(expected);
            for (int i = 0; i < fields.Length; ++i)
                if (!Object.Equals(fields[i].GetValue(report, null), values[i]))
                    throw new InvalidOperationException("ViGEm report self-test failed: " + names[i]);
        }

        public void SelfTest()
        {
            PadState pad = new PadState();
            Check(pad);
            pad.Buttons = 0xF3FF;
            pad.LX = -32768;
            pad.LY = 32767;
            pad.RX = -12345;
            pad.RY = 12345;
            pad.LT = 107;
            pad.RT = 128;
            Check(pad);
            pad.LT = 0;    // Проверяем независимое отпускание каждого курка.
            Check(pad);
            pad.RT = 0;
            Check(pad);
            Check(new PadState());
        }

        public static void CheckLibrary(string dllPath)
        {
            Assembly library = Assembly.LoadFrom(dllPath);
            Console.WriteLine("ViGEm: {0}", library.FullName);
            Type type = library.GetType(
                "Nefarius.ViGEm.Client.Targets.Xbox360.Xbox360Report", false);
            if (type == null)
            {
                Console.WriteLine("Legacy report not present; legacy test skipped.");
                return;
            }
            new LegacyXboxReport(type).SelfTest();
            Console.WriteLine("ViGEm report self-test passed.");
        }
    }

    // В разных версиях ViGEm.NET используются разные способы отправки отчётов.
    // Поддерживаем и старый SendReport, и более новый SubmitReport.
    internal sealed class VirtualXbox : IDisposable
    {
        private object client, controller;
        private LegacyXboxReport legacyReport;
        private MethodInfo disconnect, send, setButtons, setButton, setAxis, setSlider;
        private object[] axes, sliders, buttons;
        private static readonly string[] buttonNames = {
            "Up", "Down", "Left", "Right", "Start", "Back",
            "LeftThumb", "RightThumb", "LeftShoulder", "RightShoulder",
            "A", "B", "X", "Y"
        };
        private static readonly ushort[] buttonMasks = {
            0x1, 0x2, 0x4, 0x8, 0x10, 0x20, 0x40, 0x80,
            0x100, 0x200, 0x1000, 0x2000, 0x4000, 0x8000
        };

        public string Api { get; private set; }

        private static MethodInfo Method(Type type, string name, int count)
        {
            foreach (MethodInfo method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public))
                if (method.Name == name && method.GetParameters().Length == count)
                    return method;
            return null;
        }

        private static MethodInfo Required(Type type, string name, int count)
        {
            MethodInfo method = Method(type, name, count);
            if (method == null) throw new MissingMethodException(type.FullName, name);
            return method;
        }

        private static object NamedValue(Type type, string name)
        {
            if (type.IsEnum) return Enum.Parse(type, name);
            FieldInfo field = type.GetField(name, BindingFlags.Public | BindingFlags.Static);
            if (field != null) return field.GetValue(null);
            PropertyInfo property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Static);
            if (property != null) return property.GetValue(null, null);
            throw new MissingMemberException(type.FullName, name);
        }

        private static object[] NamedValues(Type type, params string[] names)
        {
            object[] result = new object[names.Length];
            for (int i = 0; i < names.Length; ++i) result[i] = NamedValue(type, names[i]);
            return result;
        }

        private static object CreateController(object client, Assembly library)
        {
            // В старой библиотеке Xbox360Controller создаётся конструктором.
            // В новой — фабрикой ViGEmClient.CreateXbox360Controller.
            foreach (MethodInfo method in client.GetType().GetMethods())
            {
                if (method.Name != "CreateXbox360Controller") continue;
                ParameterInfo[] args = method.GetParameters();
                object[] values = new object[args.Length];
                bool optional = true;
                for (int i = 0; i < args.Length; ++i)
                {
                    if (!args[i].IsOptional) { optional = false; break; }
                    values[i] = args[i].DefaultValue;
                }
                if (optional) return method.Invoke(client, values);
            }
            Type oldType = library.GetType("Nefarius.ViGEm.Client.Targets.Xbox360Controller", true);
            foreach (ConstructorInfo ctor in oldType.GetConstructors())
            {
                ParameterInfo[] args = ctor.GetParameters();
                if (args.Length != 1 || !args[0].ParameterType.IsInstanceOfType(client)) continue;
                return ctor.Invoke(new object[] { client });
            }
            throw new MissingMethodException("No compatible Xbox360Controller factory or constructor.");
        }

        public VirtualXbox(string dllPath)
        {
            try
            {
                Assembly library = Assembly.LoadFrom(dllPath);
                Console.WriteLine("ViGEm: {0}", library.FullName);
                client = Activator.CreateInstance(library.GetType("Nefarius.ViGEm.Client.ViGEmClient", true));
                controller = CreateController(client, library);
                Type type = controller.GetType();
                disconnect = Required(type, "Disconnect", 0);

                MethodInfo legacySend = Method(type, "SendReport", 1);
                MethodInfo modernSend = Method(type, "SubmitReport", 0);
                if (modernSend != null && type.GetProperty("AutoSubmitReport") != null)
                {
                    Api = "SubmitReport";
                    type.GetProperty("AutoSubmitReport").SetValue(controller, false, null);
                    send = modernSend;
                    setAxis = Required(type, "SetAxisValue", 2);
                    setSlider = Required(type, "SetSliderValue", 2);
                    setButtons = Method(type, "SetButtonsFull", 1);
                    if (setButtons == null)
                    {
                        setButton = Required(type, "SetButtonState", 2);
                        buttons = NamedValues(setButton.GetParameters()[0].ParameterType, buttonNames);
                    }
                    axes = NamedValues(setAxis.GetParameters()[0].ParameterType,
                        "LeftThumbX", "LeftThumbY", "RightThumbX", "RightThumbY");
                    sliders = NamedValues(setSlider.GetParameters()[0].ParameterType,
                        "LeftTrigger", "RightTrigger");
                }
                else if (legacySend != null)
                {
                    Api = "SendReport (properties)";
                    send = legacySend;
                    Type reportType = send.GetParameters()[0].ParameterType;
                    if (reportType.IsByRef) reportType = reportType.GetElementType();

                    // SetButtons / SetButtonState в этой DLL — методы расширения.
                    // Они не нужны: SendReport читает семь свойств полного отчёта.
                    legacyReport = new LegacyXboxReport(reportType);
                    legacyReport.SelfTest();
                    Console.WriteLine("ViGEm report self-test passed.");
                }
                else throw new MissingMethodException("No supported ViGEm report API.");

                Required(type, "Connect", 0).Invoke(controller, null);
                Submit(new PadState());
                Console.WriteLine("Xbox connected, API: {0}", Api);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private static object ButtonValue(MethodInfo method, ushort value)
        {
            Type arg = method.GetParameters()[0].ParameterType;
            return arg.IsEnum ? Enum.ToObject(arg, value) : Convert.ChangeType(value, arg);
        }

        public void Submit(PadState pad)
        {
            if (legacyReport != null)
            {
                send.Invoke(controller, new object[] { legacyReport.Create(pad) });
                return;
            }

            if (setButtons != null)
                setButtons.Invoke(controller, new object[] { ButtonValue(setButtons, pad.Buttons) });
            else
                for (int i = 0; i < buttonMasks.Length; ++i)
                    setButton.Invoke(controller, new object[] { buttons[i], (pad.Buttons & buttonMasks[i]) != 0 });

            short[] valuesAxis = { pad.LX, pad.LY, pad.RX, pad.RY };
            byte[] valuesSlider = { pad.LT, pad.RT };
            for (int i = 0; i < axes.Length; ++i)
                setAxis.Invoke(controller, new object[] { axes[i], valuesAxis[i] });
            for (int i = 0; i < sliders.Length; ++i)
                setSlider.Invoke(controller, new object[] { sliders[i], valuesSlider[i] });
            send.Invoke(controller, null);
        }

        public void Dispose()
        {
            if (controller != null)
            {
                try { if (send != null) Submit(new PadState()); } catch { }
                try { if (disconnect != null) disconnect.Invoke(controller, null); } catch { }
                try { if (controller is IDisposable) ((IDisposable)controller).Dispose(); } catch { }
                controller = null;
            }
            if (client != null)
            {
                try { if (client is IDisposable) ((IDisposable)client).Dispose(); } catch { }
                client = null;
            }
        }
    }

    public static class Bridge
    {
        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint period);
        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint period);

        private static Joystick OpenDeck(DirectInput direct, IntPtr hwnd, out Guid instanceGuid)
        {
            instanceGuid = Guid.Empty;
            foreach (DeviceInstance device in direct.GetDevices(DeviceClass.GameControl, DeviceEnumerationFlags.AttachedOnly))
            {
                if (!device.ProductGuid.ToString().StartsWith("01041d6b", StringComparison.OrdinalIgnoreCase))
                    continue;

                Joystick joystick = new Joystick(direct, device.InstanceGuid);
                try
                {
                    joystick.SetCooperativeLevel(hwnd, CooperativeLevel.Background | CooperativeLevel.NonExclusive);
                    joystick.Acquire();
                    instanceGuid = device.InstanceGuid;
                    return joystick;
                }
                catch
                {
                    joystick.Dispose();
                    throw;
                }
            }
            return null;
        }

        public static void SelfTest(string vigemPath)
        {
            Mapping.SelfTest();
            Console.WriteLine("Mapping self-test passed.");
            LegacyXboxReport.CheckLibrary(vigemPath);
        }

        public static void Run(string vigemPath, int intervalMs)
        {
            Mapping.SelfTest();
            Console.WriteLine("Mapping self-test passed.");
            Application.EnableVisualStyles();
            Form form = new Form();
            form.Text = "DeckJoy Bridge";
            form.ClientSize = new Size(310, 120);
            form.FormBorderStyle = FormBorderStyle.FixedToolWindow;
            form.StartPosition = FormStartPosition.CenterScreen;
            form.BackColor = Color.FromArgb(24, 27, 32);
            form.ForeColor = Color.White;
            form.Font = new Font("Consolas", 10);

            Label status = new Label();
            status.SetBounds(10, 10, 290, 42);
            status.Text = "Connecting...";
            Label values = new Label();
            values.SetBounds(10, 55, 290, 52);
            values.Text = "LT:000 RT:000";
            form.Controls.Add(status);
            form.Controls.Add(values);

            bool stop = false;
            form.FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                stop = true;
                e.Cancel = true;
            };
            form.Show();

            DirectInput direct = null;
            Joystick joystick = null;
            VirtualXbox xbox = null;
            Guid deviceGuid = Guid.Empty;
            bool armed = false;
            long lastAttachCheck = -10000;
            long nextConnect = 0;
            long lastUi = -1000;
            Stopwatch clock = Stopwatch.StartNew();
            bool preciseTimer = timeBeginPeriod(1) == 0;
            try
            {
                direct = new DirectInput();
                xbox = new VirtualXbox(vigemPath);
                while (!stop)
                {
                    Application.DoEvents();
                    if (stop) break;
                    long now = clock.ElapsedMilliseconds;
                    PadState pad = new PadState();
                    JoystickState input = null;

                    if (joystick == null && now >= nextConnect)
                    {
                        nextConnect = now + 1000;
                        try
                        {
                            joystick = OpenDeck(direct, form.Handle, out deviceGuid);
                            if (joystick != null)
                            {
                                armed = false;
                                status.Text = "Release both triggers to start.";
                                Console.WriteLine("DeckJoy connected.");
                            }
                        }
                        catch (Exception ex) { Console.WriteLine("DeckJoy open: " + ex.Message); }
                    }

                    if (joystick != null)
                    {
                        try
                        {
                            // Проверка подключения нужна даже при успешном Poll:
                            // DirectInput иногда возвращает нулевое состояние после отключения.
                            if (now - lastAttachCheck >= 250)
                            {
                                lastAttachCheck = now;
                                if (!direct.IsDeviceAttached(deviceGuid))
                                    throw new InvalidOperationException("DeckJoy disconnected.");
                            }

                            // Читаем ТЕКУЩЕЕ состояние, а не очередь изменений событий.
                            joystick.Poll();
                            input = joystick.GetCurrentState();
                            if (!armed && input.Z <= 256 && input.RotationZ <= 256)
                            {
                                armed = true;
                                status.Text = "DeckJoy -> Xbox connected";
                                Console.WriteLine("Input armed.");
                            }
                            if (armed) pad = Mapping.ConvertState(input);
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine("Input lost: " + ex.Message);
                            try { joystick.Unacquire(); } catch { }
                            joystick.Dispose();
                            joystick = null;
                            input = null;
                            armed = false;
                            pad = new PadState();
                            nextConnect = now + 500;
                        }
                    }

                    if (joystick == null) status.Text = "Waiting for DeckJoy...";

                    // Даже при неизменном состоянии повторяем полный отчёт каждые N мс.
                    // При обрыве связи все кнопки, оси и курки принудительно обнулены.
                    xbox.Submit(pad);

                    if (now - lastUi >= 80)
                    {
                        lastUi = now;
                        values.Text = String.Format("LT:{0:000}  RT:{1:000}\n{2}   {3} ms target",
                            pad.LT, pad.RT, xbox.Api, intervalMs);
                        values.ForeColor = pad.LT == 0 && pad.RT == 0 ? Color.PaleGreen : Color.Gold;
                    }
                    Thread.Sleep(intervalMs);
                }
            }
            finally
            {
                if (xbox != null) xbox.Dispose();
                if (joystick != null)
                {
                    try { joystick.Unacquire(); } catch { }
                    joystick.Dispose();
                }
                if (direct != null) direct.Dispose();
                if (preciseTimer) timeEndPeriod(1);
                form.Dispose();
            }
        }
    }
}
