using System.Drawing;
using Microsoft.Win32;

namespace ControlePTZ.Windows
{
    /// <summary>
    /// Tema claro ou escuro e a cor de destaque que a pessoa escolheu no Windows. Os tons são os mesmos que a
    /// Calculadora e as Configurações usam: um degrau mais escuro no tema claro, dois mais claros no escuro.
    /// </summary>
    internal sealed class Tema
    {
        private const string Raiz = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\";
        private const int ClaroDois = 1, EscuroUm = 4, TamanhoDaPaleta = 32;

        public Tema(bool claro, byte[] paleta)
        {
            Fundo = claro ? Color.FromArgb(0xF3, 0xF3, 0xF3) : Color.FromArgb(0x20, 0x20, 0x20);
            Texto = claro ? Color.FromArgb(0x1B, 0x1B, 0x1B) : Color.White;
            Escuro = !claro;
            DestaqueNoClaro = Tom(paleta, EscuroUm) ?? "#0067C0";
            DestaqueNoEscuro = Tom(paleta, ClaroDois) ?? "#4CC2FF";
        }

        public static Tema DoWindows() => new Tema(
            Registry.GetValue(Raiz + @"Themes\Personalize", "AppsUseLightTheme", 1) as int? != 0,
            Registry.GetValue(Raiz + @"Explorer\Accent", "AccentPalette", null) as byte[]);

        public bool Escuro { get; }
        public Color Fundo { get; }
        public Color Texto { get; }
        public string DestaqueNoClaro { get; }
        public string DestaqueNoEscuro { get; }

        private static string Tom(byte[] paleta, int qual) =>
            paleta == null || paleta.Length < TamanhoDaPaleta ? null : $"#{paleta[qual * 4]:X2}{paleta[qual * 4 + 1]:X2}{paleta[qual * 4 + 2]:X2}";
    }
}
