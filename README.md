# IperfTestRunner

Cliente (e servidor) gráfico do [iperf3](https://iperf.fr) para Windows, pensado para rodar um teste de throughput e latência direto do notebook do técnico, sem precisar de hardware físico de teste na ponta — o servidor de destino muda a cada teste, então o programa não fixa nada: só pede IP:porta.

Criado por [Rafael Diego](https://github.com/quackroot).

![Tela do Modo Cliente](screenshots/modo-cliente.png)

## O que ele faz

- Paridade com um formulário completo de teste iperf3: protocolo TCP/UDP, duração, streams paralelos, bandwidth alvo, reverse/bidirecional e, no modo avançado, janela TCP, MSS, ToS e bind address.
- Gráfico ao vivo de throughput + latência (RTT medido por um `ping` rodando em paralelo, já que o iperf3 não mede RTT diretamente em TCP).
- Critérios de aprovação configuráveis (throughput mínimo, jitter máximo, perda máxima, retransmissões máximas), com veredito automático de aprovado/reprovado.
- Aviso automático se o teste ficar mais de 8s sem receber dado nenhum (indício de IP/porta/firewall errado).
- Relatório `.txt` salvo automaticamente por teste.
- Perfis de teste salvos e reaplicáveis, para não redigitar sempre os mesmos parâmetros.
- Comparação lado a lado entre relatórios já salvos.
- Modo Servidor (`iperf3 -s`) com gráfico ao vivo e log de conexões recebidas — útil para testar direto entre dois notebooks, sem depender de um servidor central.

![Tela do Modo Servidor](screenshots/modo-servidor.png)

## Como usar

1. Baixe o `.exe` e o certificado em [`Distribuir/`](Distribuir/).
2. Siga o passo a passo do [`Distribuir/LEIA-ME.html`](Distribuir/LEIA-ME.html) — inclui como confiar no certificado caso o Windows bloqueie a execução (Smart App Control / editor não reconhecido).

## Compilando a partir do código-fonte

O projeto é um único arquivo (`Program.cs`), compilado com o compilador C# que já vem no Windows — não precisa de Visual Studio nem de pacotes externos:

```bash
csc.exe /target:winexe /reference:System.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.DataVisualization.dll /win32icon:icon.ico /out:IperfTestRunner.exe Program.cs
```

(`csc.exe` normalmente está em `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\`)

O binário do `iperf3` para Windows não vem junto do código-fonte — baixe o build oficial em [iperf.fr](https://iperf.fr/iperf-download.php) e coloque `iperf3.exe` + `cygwin1.dll` ao lado do `.exe` compilado (ou use os que já estão em [`Distribuir/`](Distribuir/)).

## Requisitos

- Windows 10/11
- O Modo Cliente roda sem precisar de Administrador. Só o Modo Servidor + o botão de liberar porta no Firewall pedem elevação (UAC), e só quando clicados.

## Aviso

Projeto pessoal, sem afiliação com nenhuma empresa. O binário do iperf3 incluso é o build comunitário oficial para Windows referenciado no próprio site [iperf.fr](https://iperf.fr).

## Licença

[MIT](LICENSE) — use, copie e modifique à vontade, mantendo o crédito.
