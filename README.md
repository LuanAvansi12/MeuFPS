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

## Tipografia

A interface usa fontes locais do sistema como alternativa para SF Pro. Nenhum arquivo de fonte da Apple é distribuído aqui. A licença da fonte Inter incluída está em `Assets/Fonts/LICENSE-Inter.txt`.

## Ícone do aplicativo

O ícone Turbo é um desenho original do MeuFPS, feito com geometria vetorial e a paleta do projeto. O PNG mestre e o ICO foram produzidos para o aplicativo sem incorporar imagens, fontes ou bibliotecas de terceiros ao ícone.
