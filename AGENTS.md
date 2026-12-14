# Правила проекта TrayCharge

## Перед каждым пушем — проверять и исправлять ошибки

Перед `git push` обязательно:

Проверить CI и Release текущего HEAD main. Если проверки ещё идут, дождаться результата; если упали, изучить логи и пушить только исправления до восстановления зелёной сборки. Не добавлять новые функции поверх красного CI.

1. **Сборка и тесты.** Проверять через GitHub Actions на Windows после push в main; локальный .NET SDK не требуется. Release обязан пройти сборку и тесты до публикации. При ошибке исправить и повторить проверку.
2. **Версия.** Каждый новый коммит в `main` должен приходить с `<Version>` в `Directory.Build.props` больше последнего тега `v*`. Иначе Release-экшен упадёт с ошибкой «already tagged at another commit». Подъём версии — по semver от сообщений коммитов (хук делает это сам):
   - `feat:` → minor, `fix:` → patch, `!:` или `BREAKING CHANGE:` → major.
3. **Pre-push хук.** Версию проверяет и поднимает хук `.githooks/pre-push` (вызывает `.github/scripts/ensure-version-before-push.ps1`). Он создаёт коммит `chore(release): vX.Y.Z`, останавливает пуш — после этого запушить ещё раз. Хук — локальная настройка git, в репозиторий не попадает; после нового клона подключать:
   ```
   git config core.hooksPath .githooks
   ```
4. **Проверка экшенов после пуша.** После пуша убедиться, что workflows прошли (`gh run list --limit 3`), падения — разобрать и исправить.

## Соглашения

- Сообщения коммитов — conventional commits (`feat:`, `fix:`, `chore:`, `test:`, `ci:`): их парсит pre-push хук для выбора типа версии.
- Версия релиза живёт только в `Directory.Build.props` (`<Version>MAJOR.MINOR.PATCH</Version>`); тег `v<версия>` создаёт Release-экшен при пуше в `main`.
- В `main` пушим напрямую; CI (`ci.yml`) гоняется на push в main и pull request'ы, Release (`release.yml`) — на пуш в `main`.
