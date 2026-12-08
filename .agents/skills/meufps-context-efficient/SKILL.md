---
name: meufps-context-efficient
description: Trabalhe no MeuFPS com investigação focada e baixo uso de contexto. Use em manutenção, correções, implementação e diagnóstico do aplicativo WPF.
---

# Eficiência de contexto no MeuFPS

Comece por `README.md`, `AGENTS.md` e `git status --short`. Reaproveite fatos já confirmados nesta conversa e não releia arquivos inteiros sem necessidade.

Localize arquivos com `rg` e leia somente os trechos ligados ao fluxo afetado. Para mudanças visuais, identifique primeiro os recursos compartilhados em `App.xaml`, `Resources/` e `Components/`; para lógica, trace os chamadores antes de editar.

Faça a menor alteração que resolva a tarefa. Preserve alterações locais não relacionadas. Ao terminar, revise `git diff --check` e o diff dos arquivos tocados. Execute build, testes ou validação visual apenas na medida em que a alteração exigir e relate o que não foi possível executar.

Não use esta skill para substituir uma auditoria de segurança, um teste exigido pelo usuário ou uma investigação que necessite de contexto adicional.
