# Интеграция Space-Toolbox

- [x] Обновить master быстрым перемещением, создать engine-space. Исходная пара: контент 0c8e076ee0dcea171332b815fde6cc9a48d472e5, Quiet 62d7c07fa68b0cd9a1e20bae2e0b05381fa57b04.
- [x] В отдельном рабочем дереве восстановить вложенные модули, собрать исходную пару, прогнать unit/integration (`A-engine`: 5160/5160, `A-content`: `Content.Tests` 536/537, `AdminSpawnDisconnectTest` 1/1).
- [x] Проверить обновление Quiet и официальный upstream (`UpstreamSync` 41b31bf61 -> влит в `engine-space` 58dce012c); прогнать тесты движка (5200/5200) и адаптировать контент под `PlacementSystem` (#7300) и `FixtureShapeSerializer` (#7266).
- [x] Закончить реестры CM, Starlight, DeepLagoon, Lupine и CQuarian в `Space-Toolbox/OpenSpaceAudit` (2751/2751 записей, 0 pending, `MANIFEST.md`). Проверены происхождение, зависимости и лицензии.
- [x] Интегрировать прошедшие отбор 20 MIT-патчей доноров (DeepLagoon 2, Starlight 10, Lupine 8) + 2 фикса совместимости. Прогнать тесты State C (`C-engine`: 5256/5256, `C-content`: `Content.Tests` 536/537, `AdminSpawnDisconnectTest` 1/1, smoke-старт `Content.Trauma.Server` с 0 `[ERRO]`/`[FATL]`).
- [ ] Проверить Release-сборку, `Content.Packaging`, сравнительные бенчмарки A/B/C (включая `net.pvs_share_states_verify`), GUI-клиент и чистый рекурсивный checkout после публикации. Закрепить gitlink контента после выбора remote владельцем.

Ветки обоих репозиториев локальные. Публикация требует решения владельца. Сборочный стенд baseline: `C:/Users/al/.codex/worktrees/EngineBaseline/open-space`. Исходный gitlink доступен из master. Локальная правка `.agents/skills/code-review/SKILL.md` принадлежит пользователю.

## Контрольная точка 3

- [x] `A-engine` (`62d7c07fa`): restore 0, Debug build 0, тесты 5160 passed / 0 failed.
- [x] `A-content` (`0c8e076ee0`): modules 0, restore 0, Tools build 0, `Content.Tests` 536 passed / 1 skipped / 0 failed (35s), `AdminSpawnDisconnectTest` 1/1 passed (2m11s).
- [x] `B-engine` (`UpstreamSync` `41b31bf61`, влит в `engine-space` `58dce012c`): Debug build 0, тесты 5200 passed / 0 failed.
- [x] `open-space` (`01a53fe6cd`): 14 файлов адаптированы под перенос `PlacementManager` -> `PlacementSystem` (#7300). Tools build 0, `Content.Tests` 536/537 passed.
- [x] Найдена и устранена регрессия совместимости upstream `#7266` (`FixtureShapeSerializer`): `022afba35` сохраняет оптимизацию и поддерживает опущенный `shape:` и пустой `!type:PhysShapeAabb` `ValueDataNode` (`Fixtures_Test` 14/14).
- [x] Перенесены 20 MIT-патчей доноров через `cherry-pick -x` (P0 краши/корректность, P0 безопасность протокола, P1 оптимизации; `net.pvs_share_states` оставлен opt-in `false` по умолчанию) + `54ab33faa` (`BaseTransferImpl`). `C-engine` тесты: **5256 passed / 0 failed**.
- [x] Финализированы все 5 реестров (`OpenSpaceAudit/*/ledger.jsonl`, 2751 записей, 0 pending) и [MANIFEST.md](../Space-Toolbox/OpenSpaceAudit/MANIFEST.md): `already-present`=2423, `accepted`=20, `blocked-license`=4 (CQuarian LuaCorp AGPLv3), `donor-specific`=59, `superseded-or-reverted`=79, `deferred-no-measurement`=166.
- [x] `C-content` (`open-space` + `Space-Toolbox` `1666e5aa0`): restore 0, Tools build 0, `Content.Tests` 536 passed / 1 skipped / 0 failed (24s), `AdminSpawnDisconnectTest` 1/1 passed (42s), изолированный smoke-запуск `Content.Trauma.Server` (порт 12129, отдельный config/data-dir) прошёл загрузку конфигов/прототипов/Toolshed/GameTicker с 0 `[ERRO]`/`[FATL]` и пустым stderr.

Для возврата к исходной паре создать отдельный checkout контента на `0c8e076ee0dcea171332b815fde6cc9a48d472e5` и выполнить `git submodule update --init --recursive`. Версия клиента должна соответствовать этому же checkout. До публикации для клонирования локального форка использовать `D:/code/Space-Toolbox`. Docker-проверки пропущены из-за недоступной виртуализации.

## Передача следующему агенту

1. Движок `Space-Toolbox` (`engine-space`) и контент `open-space` (`engine-space`) готовы и проверены на Tools build, `RobustToolbox.slnx` (5256/5256), `Content.Tests` (536/537), `AdminSpawnDisconnectTest` (1/1) и smoke-запуске сервера. Все журналы в `D:/code/EngineSpaceLogs`.
2. Активный gitlink `RobustToolbox` в индексе `open-space` оставлен исходным до публикации целевого remote (локальный checkout внутри `D:/code/open-space/RobustToolbox` установлен на State C `1666e5aa0`). Пользовательскую правку `.agents/skills/code-review/SKILL.md` не коммитить.
3. Следующие шаги при продолжении: прогнать Release-сборку и `Content.Packaging` в отдельной чистой копии (помнить, что `Content.Packaging` очищает `bin`), снять сравнительные бенчмарки A/B/C (в т.ч. `net.pvs_share_states` + `net.pvs_share_states_verify` на стенде с несколькими клиентами), выполнить ручную проверку GUI-клиента. После разрешения владельца опубликовать `Space-Toolbox/engine-space`, обновить `.gitmodules` и gitlink в `open-space` и проверить чистый `git clone --recurse-submodules`.
