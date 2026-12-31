using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace ControlePTZ.Motor
{
    /// <summary>
    /// O processo que fala com a câmera. Fica separado do painel porque um driver de vídeo pode travar:
    /// assim só ele trava, e o painel o troca por outro.
    /// </summary>
    public static class ProcessoMotor
    {
        private const int Passo = 10;

        public static int Rodar(TextReader entrada, TextWriter saida, IFabricaCameras fabrica)
        {
            var relogio = Stopwatch.StartNew();
            long Agora() => relogio.ElapsedMilliseconds + 1000;

            var pedidos = new ConcurrentQueue<string>();
            var eventos = new BlockingCollection<string>(1000);
            var chegou = new AutoResetEvent(false);
            bool acabou = false;

            var leitora = new Thread(() =>
            {
                try { for (string linha; (linha = entrada.ReadLine()) != null;) { pedidos.Enqueue(linha); chegou.Set(); } }
                catch (Exception e) when (e is IOException || e is ObjectDisposedException) { }
                Volatile.Write(ref acabou, true);
                chegou.Set();
            }) { IsBackground = true, Name = "Pedidos" };

            // Escrever em outra thread: se o painel parar de ler, a câmera ainda recebe a parada.
            var escritora = new Thread(() =>
            {
                try { foreach (string linha in eventos.GetConsumingEnumerable()) { saida.WriteLine(linha); saida.Flush(); } }
                catch (Exception e) when (e is IOException || e is ObjectDisposedException) { Volatile.Write(ref acabou, true); }
            }) { IsBackground = true, Name = "Eventos" };

            using (var motor = new MotorCamera(fabrica, e => eventos.TryAdd(Json.Escrever(e))))
            {
                leitora.Start();
                escritora.Start();
                while (true)
                {
                    bool ultima = Volatile.Read(ref acabou);
                    while (pedidos.TryDequeue(out string linha))
                    {
                        Pedido pedido = Entender(linha);
                        if (pedido != null) motor.Receber(pedido, Agora());
                    }
                    motor.Tick(Agora());
                    if (ultima) break;
                    chegou.WaitOne(Passo);
                }

                // O painel foi embora: para a câmera e fica o bastante para repetir a parada.
                motor.Receber(new Pedido { Tipo = "parar" }, Agora());
                for (long fim = Agora() + 300; Agora() < fim; Thread.Sleep(Passo)) motor.Tick(Agora());
            }
            eventos.CompleteAdding();
            escritora.Join(500);
            return 0;
        }

        private static Pedido Entender(string linha)
        {
            try { return Json.Ler<Pedido>(linha); }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException) { return null; }
        }
    }
}
