# Spec Delta

## ADDED Requirements

### Requirement: Menu and mode selection Play Mode tests

Play Mode tests SHALL verify the menu and mode selection flow through the real menu buttons: the menu-at-start state, mode switching (preview track regeneration with the mode's part count and the preview ball re-placed on the new track), the selected mode's visual highlight, no regeneration when the already-selected mode is re-selected, and Play starting a session on the already-built preview track without regenerating it. All input SHALL go through the real UI buttons only.

#### Scenario: Menu state at start

- **WHEN** the game scene loads without starting a session
- **THEN** the menu screen is shown with the Normal mode selected by default, the HUD is hidden, a preview track exists and a ball stands on the track's first block (waiting, not rolling)

#### Scenario: Mode switch regenerates the preview track

- **WHEN** a mode button of a different mode is pressed through the real button
- **THEN** the preview track is regenerated with that mode's part count (Easy 3, Normal 2, Hard 1), the preview ball is re-placed on the new track's first block, and the session state stays Menu

#### Scenario: Re-selecting the same mode keeps the track

- **WHEN** the button of the already-selected mode is pressed again
- **THEN** the preview track block sequence is unchanged and the preview ball stays on its current block

#### Scenario: Selected mode highlight

- **WHEN** a mode is selected in the menu
- **THEN** the selected mode's button image is tinted differently from the other modes' buttons, and the highlight follows each mode selection

#### Scenario: Play starts on the built preview track

- **WHEN** a mode is selected and Play is pressed through the real button
- **THEN** the session starts on the same block sequence the preview track had, the ball rolls immediately without waiting for a tap, and the track continues generating from where the preview ended

### Requirement: Pause Play Mode tests

Play Mode tests SHALL verify the pause flow through the HUD pause button and the pause screen: pause freezes the simulation entirely, taps are ignored while paused, Continue resumes the session in place, Exit to Menu from pause resets to the menu, and pause toggles outside the Playing state do not change the session state.

#### Scenario: Pause button pauses

- **WHEN** the HUD pause button is pressed during a Playing session
- **THEN** the session state becomes Paused, the pause screen is shown and the HUD is hidden

#### Scenario: Simulation freezes while paused

- **WHEN** a snapshot of the ball position and direction, score, level, combo, maximum combo and block fall state is taken at pause and compared after many frames while paused
- **THEN** every snapshot value is unchanged (the ball does not move, the score does not grow, no block progresses toward falling)

#### Scenario: Taps while paused are ignored

- **WHEN** tap events are emitted while the session is Paused
- **THEN** the session state does not change and the ball does not turn

#### Scenario: Continue resumes in place

- **WHEN** the Continue button is pressed while paused
- **THEN** the session returns to Playing from the same frozen state, the pause screen hides and the HUD is shown again

#### Scenario: Exit to menu from pause

- **WHEN** the Exit to Menu button on the pause screen is pressed
- **THEN** the session resets fully to the Menu state, the menu screen is shown and the next session starts from zero progress

#### Scenario: Pause toggle outside Playing is inert

- **WHEN** a pause toggle event is emitted while the session is in Menu, Falling or GameOver state
- **THEN** the session state does not change

### Requirement: Death and results Play Mode tests

Play Mode tests SHALL verify the death and results flow end to end: a session where the bot stops steering leads to a fall, the results screen appears after the game-over delay with the session's final texts, the new-record marker follows the stored high score in PlayerPrefs, taps made while falling do not skip or restart the results screen, Play Again restarts the same mode, and the results Menu button returns to the mode selection screen.

#### Scenario: Fall leads to the results screen

- **WHEN** the bot stops steering and the ball falls off the track
- **THEN** the session transitions Playing → Falling → (after the configured game-over delay) GameOver, the results screen is shown with the final score, the record and the max combo, and the HUD is hidden

#### Scenario: New record marker and persistence

- **WHEN** a session ends with a score greater than the mode's stored high score (the records are cleared before the run)
- **THEN** the results screen shows the new-record marker, the results record text shows the session score, and the mode's high score in PlayerPrefs equals the session score

#### Scenario: Not beaten keeps the stored record

- **WHEN** a session ends with a score lower than a pre-seeded large high score in PlayerPrefs
- **THEN** the new-record marker is hidden, the results record text shows the stored record, and the stored value is unchanged

#### Scenario: Taps while falling are ignored

- **WHEN** tap events are emitted while the session is Falling
- **THEN** the results screen appears after the delay and stays open; no restart happens and the taps are not accumulated

#### Scenario: Play Again restarts the same mode

- **WHEN** the Play Again button is pressed on the results screen
- **THEN** a new session of the same mode starts in the Playing state with reset progress (score from zero), the results screen hides and the HUD is shown

#### Scenario: Results Menu button returns to the menu

- **WHEN** the Menu button on the results screen is pressed
- **THEN** the session resets fully, the mode selection screen is shown and the next Play starts a fresh session

### Requirement: View pooling Play Mode tests

Play Mode tests SHALL verify the pooled view lifecycle during live play and across a full session reset: while the session plays and after a fall → results → Play Again cycle, the block, crystal and golden-crystal pools never instantiate new views beyond their warm-up growth, and every session reset releases the live views back to the pools instead of destroying them.

#### Scenario: Live play reuses pooled views

- **WHEN** a seeded bot session plays for several seconds after pool warm-up
- **THEN** the total instance count of each view pool (blocks, regular crystals, golden crystals) does not grow: every newly generated block and spawned crystal reuses a pooled view and no GameObject is instantiated during play

#### Scenario: Session reset releases views instead of destroying

- **WHEN** the ball falls, the results screen appears and the player restarts via Play Again
- **THEN** the pool instance counts are the same before the fall and after the restart: no view was destroyed on reset and the new session reuses the released views
