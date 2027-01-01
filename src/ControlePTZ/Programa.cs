using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using ControlePTZ.Motor;
using ControlePTZ.Nucleo;
using ControlePTZ.Windows;

namespace ControlePTZ
{
    /// <summary>
    /// O mesmo .exe faz dois papéis: sem argumentos abre o painel; com --motor fala com a câmera.
    /// Para testes: --pasta C:\lugar guarda tudo em outra pasta e --sem-teclado não escuta o teclado.
    /// </summary>
    internal static class Programa
    {
        [STAThread]
        private static int Main(string[] argumentos)
        {
            if (argumentos.Contains(ClienteMotor.Argumento)) return RodarMotor();
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) => CarregarEmbutida(new AssemblyName(e.Name).Name);
            return AbrirPainel(argumentos);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int AbrirPainel(string[] argumentos)
        {
            int onde = Array.IndexOf(argumentos, "--pasta");
            string outra = onde >= 0 && onde + 1 < argumentos.Length ? Path.GetFullPath(argumentos[onde + 1]) : null;
            string Pasta(Environment.SpecialFolder qual) => outra ?? Path.Combine(Environment.GetFolderPath(qual), "ControlePTZ");
            string dados = Pasta(Environment.SpecialFolder.ApplicationData), local = Pasta(Environment.SpecialFolder.LocalApplicationData);

            using (var unica = new Mutex(false, @"Local\ControlePTZ" + (outra == null ? "" : outra.GetHashCode().ToString("X"))))
            {
                if (!Pegar(unica))
                {
                    var todas = (IntPtr)0xFFFF;
                    Nativo.PostMessage(todas, Janela.MensagemMostrar, IntPtr.Zero, IntPtr.Zero);
                    return 0;
                }

                var registro = new Registro(local);
                registro.Escrever($"Abriu a versão {Regente.Versao}");
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (s, e) => registro.Escrever("Erro na janela: " + e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => registro.Escrever("Erro grave: " + e.ExceptionObject);
                Application.EnableVisualStyles();

                using (var regente = new Regente(dados, registro, avisaVersao: outra == null))
                using (GanchoTeclado gancho = argumentos.Contains("--sem-teclado") ? null : new GanchoTeclado(regente.Postar, registro.Escrever))
                using (var janela = new Janela(regente, gancho, new Armazem(dados), registro, local))
                {
                    regente.Comecar();
                    Application.Run(janela);
                }
                registro.Escrever("Fechou");
                return 0;
            }
        }

        private static bool Pegar(Mutex unica)
        {
            try { return unica.WaitOne(0); }
            catch (AbandonedMutexException) { return true; }
        }

        /// <summary>As bibliotecas do WebView2 estão dentro do próprio .exe.</summary>
        private static Assembly CarregarEmbutida(string nome)
        {
            using (Stream origem = Assembly.GetExecutingAssembly().GetManifestResourceStream($"dll.{nome}.dll"))
            {
                if (origem == null) return null;
                var dados = new byte[origem.Length];
                for (int lidos = 0; lidos < dados.Length;) lidos += origem.Read(dados, lidos, dados.Length - lidos);
                return Assembly.Load(dados);
            }
        }

        private static int RodarMotor()
        {
            var utf8 = new UTF8Encoding(false);
            var relogio = Stopwatch.StartNew();
            using (var entrada = new StreamReader(Console.OpenStandardInput(), utf8))
            using (var saida = new StreamWriter(Console.OpenStandardOutput(), utf8))
            {
                try { return ProcessoMotor.Rodar(entrada, saida, new FabricaCameras(() => relogio.ElapsedMilliseconds)); }
                catch (Exception e)
                {
                    using (var erros = new StreamWriter(Console.OpenStandardError(), utf8)) erros.WriteLine(e.ToString().Replace("\r\n", " / "));
                    return 1;
                }
            }
        }
    }
}
