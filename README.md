# MeuFPS

Aplicativo para Windows, feito em WPF com .NET 8, para monitorar o PC e organizar ajustes de desempenho para jogos como CS2. Não garante aumento de FPS. Compare medições repetíveis antes e depois de cada ajuste.

## Compilar

Com o SDK .NET 8 instalado no Windows, execute na raiz do repositório:

```powershell
dotnet build .\MeuFPS.csproj -c Release
```

Os arquivos gerados ficam em `bin`. Para compilar e iniciar o projeto, use `dotnet run --project .\MeuFPS.csproj`. O SDK local e os executáveis não fazem parte deste repositório.

## Simulação e modo real

- Use a **simulação** para avaliar os ajustes sem alterar as configurações do Windows.
- No **modo real**, os ajustes aplicados podem modificar o Registro e outras configurações do Windows. Leia a confirmação antes de aplicar cada ajuste.
- A aba **Avançado** exibe diagnósticos do hipervisor e de proteções do Windows. Ela também inclui controles para VBS, Credential Guard e Integridade da Memória. Aplicar esses controles no modo real requer confirmação, acesso de administrador e reinicialização.
- Desativar essas proteções reduz a segurança e pode afetar recursos de virtualização e compatibilidade. A recomendação é mantê-las ativas. O app guarda os valores originais quando aplicável e oferece restauração para esses controles.
- O app grava backups, simulações e logs localmente em `%LocalAppData%\MeuFPS`. Esses dados ficam fora do repositório.

## Desempenho e partidas

A captura é opcional e só começa por comando do usuário. A integração foi preparada para o [console Intel PresentMon 2.6.1](https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.1), externo ao jogo. O caminho esperado é `PresentMon\PresentMon.exe` ao lado do MeuFPS.exe. Use somente o console oficial compatível com a arquitetura do PC. O MeuFPS não baixa, instala ou redistribui esse executável. Sem ele, o histórico e o comparador continuam disponíveis. O processo auxiliar usa ETW e consome CPU e memória enquanto captura. A política do Windows pode restringir o acesso a sessões ETW. Não há elevação automática, instalação de serviço, driver ou overlay.

O [código do PresentMon](https://github.com/GameTechDev/PresentMon/blob/v2.6.1/LICENSE.txt) usa MIT, que permite uso comercial com preservação do aviso de copyright e da licença em cópias ou partes substanciais. Antes de empacotar qualquer binário, revisar os avisos e termos dos componentes da versão escolhida. Não há endosso do fabricante ou certificação de anti-cheat.

### Método de medição

- O [console](https://github.com/GameTechDev/PresentMon/blob/v2.6.1/README-ConsoleApplication.md) envia CSV por stdout com `--v1_metrics --qpc_time`. O MeuFPS filtra por PID e separa até oito superfícies de apresentação. Usa a que tiver mais intervalos válidos. São chamadas Present, não quadros necessariamente exibidos. Menus e carregamentos também entram. O relógio QPC alinha eventos e sensores em uma linha do tempo relativa ao início da captura.
- Para intervalos positivos finitos em ms, FPS médio = 1000 / média dos intervalos. Mínimo e máximo são os inversos dos intervalos extremos. O painel usa o último segundo agrupado já concluído, atualizado no ciclo de dois segundos. Atrasos na entrega de eventos podem causar N/D. O gráfico resume os intervalos por segundo, preservando quedas de FPS ou picos de tempo nas séries longas.
- 1% e 0,1% Low = 1000 / média dos intervalos mais lentos na fração indicada, arredondando a quantidade para cima. Exigem 100 e 1000 intervalos. P95 e P99 usam a posição superior de N × percentil na lista ordenada, com mínimo de 20 e 100 intervalos.
- Possível travamento é um intervalo superior a 50 ms e a três vezes a mediana inferior, a partir de 100 intervalos. A taxa por minuto usa o tempo somado dos intervalos. É um sinal para investigar, sem diagnóstico de causa. Temperatura da CPU usa o maior valor entre sensores compatíveis já expostos por WMI. Sensores têm cadências diferentes dos frames e podem estar indisponíveis.
- Comparação B − A, percentual sobre A (N/D para base zero). Menos ms e menos picos por minuto são favoráveis. Estável significa diferença nula arredondada a duas casas, sem teste de significância. O mesmo caminho de executável é identificado por hash. Atualizações, cenas e configurações diferentes limitam a comparação.
- Limites de quatro horas ou três milhões de intervalos por captura. Até 50 arquivos ou 32 MiB em `%LocalAppData%\MeuFPS\Partidas`, descartando os mais antigos. São gravados resumos locais, sensores, ajustes observados e séries por segundo, sem CSV bruto. A exclusão manual exige confirmação.

## Tipografia

A interface usa fontes locais do sistema como alternativa para SF Pro. Nenhum arquivo de fonte da Apple é distribuído aqui. A licença da fonte Inter incluída está em `Assets/Fonts/LICENSE-Inter.txt`.

## Ícone do aplicativo

O ícone Turbo é um desenho original do MeuFPS, feito com geometria vetorial e a paleta do projeto. O PNG mestre e o ICO foram produzidos para o aplicativo sem incorporar imagens, fontes ou bibliotecas de terceiros ao ícone.
