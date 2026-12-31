using System;
using System.Runtime.InteropServices;

namespace ControlePTZ.Windows
{
    /// <summary>As funções do Windows que o .NET não oferece prontas.</summary>
    internal static class Nativo
    {
        public const int VkNumLock = 0x90, VkControl = 0x11, VkAlt = 0x12, VkWinEsquerda = 0x5B, VkWinDireita = 0x5C;
        public const int GanchoTecladoBaixoNivel = 13;
        public const uint EventoTrocaDeDesktop = 0x0020;
        public const int MensagemDpiMudou = 0x02E0, MensagemAjusteMudou = 0x001A;

        public delegate IntPtr FuncaoGancho(int codigo, IntPtr mensagem, IntPtr dados);
        public delegate void FuncaoEvento(IntPtr gancho, uint evento, IntPtr janela, int objeto, int filho, uint thread, uint hora);

        [StructLayout(LayoutKind.Sequential)]
        public struct TeclaCrua
        {
            public uint Virtual, Fisica, Bandeiras, Hora;
            public IntPtr Extra;
            public bool Estendida => (Bandeiras & 0x01) != 0;
            public bool Desceu => (Bandeiras & 0x80) == 0;
        }

        [StructLayout(LayoutKind.Sequential)] public struct Retangulo { public int Esquerda, Topo, Direita, Base; }

        [StructLayout(LayoutKind.Sequential)] private struct EntradaTeclado { public ushort Virtual, Fisica; public uint Bandeiras, Hora; public IntPtr Extra; }
        [StructLayout(LayoutKind.Explicit, Size = 40)] private struct Entrada { [FieldOffset(0)] public uint Tipo; [FieldOffset(8)] public EntradaTeclado Teclado; }

        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int tipo, FuncaoGancho funcao, IntPtr modulo, uint thread);
        [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr gancho);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr gancho, int codigo, IntPtr mensagem, IntPtr dados);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint de, uint ate, IntPtr modulo, FuncaoEvento funcao, uint processo, uint thread, uint bandeiras);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr gancho);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string nome);
        [DllImport("user32.dll")] private static extern short GetKeyState(int tecla);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int tecla);
        [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint codigo, uint tipo);
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint quantas, Entrada[] entradas, int tamanho);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr janela, out uint processo);
        [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr janela, IntPtr depois, int x, int y, int largura, int altura, uint bandeiras);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string nome);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr janela, uint mensagem, IntPtr w, IntPtr l);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr janela, int atributo, ref int valor, int tamanho);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint acesso, bool herdar, uint processo);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr identificador);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr processo, uint acesso, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int classe, out int valor, int tamanho, out int usado);

        public static bool NumLockAceso => (GetKeyState(VkNumLock) & 1) != 0;

        public static bool AtalhoApertado => Apertada(VkControl) || Apertada(VkAlt) || Apertada(VkWinEsquerda) || Apertada(VkWinDireita);

        private static bool Apertada(int tecla) => (GetAsyncKeyState(tecla) & 0x8000) != 0;

        /// <summary>Aperta a tecla Num Lock pelo usuário: a luz do teclado muda junto.</summary>
        public static bool ApertarNumLock()
        {
            const uint estendida = 0x1, subida = 0x2;
            Entrada Montar(uint bandeiras) => new Entrada { Tipo = 1, Teclado = new EntradaTeclado { Virtual = VkNumLock, Fisica = 0x45, Bandeiras = bandeiras } };
            return SendInput(2, new[] { Montar(estendida), Montar(estendida | subida) }, Marshal.SizeOf(typeof(Entrada))) == 2;
        }

        public static uint ProcessoDaFrente()
        {
            IntPtr janela = GetForegroundWindow();
            if (janela == IntPtr.Zero) return 0;
            GetWindowThreadProcessId(janela, out uint processo);
            return processo;
        }

        /// <summary>
        /// O Windows não entrega a um programa comum as teclas digitadas em um programa "como administrador".
        /// Os de outra conta, como os do sistema, nem deixam consultar: valem como elevados.
        /// </summary>
        public static bool Elevado(uint processo)
        {
            const uint consultaLimitada = 0x1000, lerToken = 0x8;
            const int elevacao = 20, acessoNegado = 5;
            IntPtr aberto = OpenProcess(consultaLimitada, false, processo);
            if (aberto == IntPtr.Zero) return Marshal.GetLastWin32Error() == acessoNegado;
            try
            {
                if (!OpenProcessToken(aberto, lerToken, out IntPtr token)) return Marshal.GetLastWin32Error() == acessoNegado;
                try { return GetTokenInformation(token, elevacao, out int valor, 4, out _) && valor != 0; }
                finally { CloseHandle(token); }
            }
            finally { CloseHandle(aberto); }
        }

        /// <summary>A barra de título com a mesma cor do resto, como nos programas do Windows 11.</summary>
        public static void PintarBarra(IntPtr janela, bool escura, System.Drawing.Color fundo)
        {
            const int modoEscuro = 20, corDaBarra = 35;
            int liga = escura ? 1 : 0, cor = System.Drawing.ColorTranslator.ToWin32(fundo);
            DwmSetWindowAttribute(janela, modoEscuro, ref liga, 4);
            DwmSetWindowAttribute(janela, corDaBarra, ref cor, 4);
        }
    }
}
