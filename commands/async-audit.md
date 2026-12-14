---
description: Async/await audit of the solution, or of given paths or a profile
argument-hint: [path... | blocking | task-lifecycle | cancellation | concurrency | disposal | aspnetcore | production | changed-files]
---

Invoke the `aspnetcore-async-auditor` skill with the Skill tool (it is `asyncawaitauditor:aspnetcore-async-auditor` when installed as a plugin) and pass the arguments below. Follow the skill's workflow and hard rules; do not restate or shortcut them here.

Skill arguments: `$ARGUMENTS` (empty means `full`)

No arguments: mode `full`. If the first token is a mode from the skill's mode table, pass it through unchanged. Otherwise treat every token as a path, project or class and use `audit $ARGUMENTS`.
