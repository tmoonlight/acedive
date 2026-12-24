## ADDED Requirements
### Requirement: Independent model connection
The plugin SHALL use a selected saved profile or explicit endpoint with separate credentials.
#### Scenario: Custom endpoint
- **WHEN** the user supplies a custom URL
- **THEN** the plugin never reuses a saved profile key for that URL

#### Scenario: Default Terra version
- **WHEN** ACEDive uses the default profile without a dedicated 6.1 entry
- **THEN** it SHALL send gpt-6.1-terra through a unique compatible saved ACEModel Terra connection, reject ambiguous routes and refuse unverified model responses

### Requirement: Desktop guide
The companion SHALL wait for a local submit, use the current display without a picker and render model-provided guidance over that display without intercepting clicks.
#### Scenario: Guide step
- **WHEN** the model returns a target
- **THEN** show a pointer and label at the mapped location and allow a new observation after the user acts

### Requirement: Autonomous desktop actions
After the user submits a goal, the companion SHALL execute routine actions without per-step prompts, re-observe after each action, respect user interruption and avoid stale input.
#### Scenario: Consecutive actions
- **WHEN** the model returns several valid actions in successive observations
- **THEN** execute them in sequence until completion, stop or an unsafe condition without asking for another submit
#### Scenario: Stale target
- **WHEN** the displayed target or foreground owner changes before a click
- **THEN** discard the stale click and re-observe automatically for recoverable changes before sending any input
#### Scenario: Unrelated motion
- **WHEN** a video, clock or caret changes pixels the action does not depend on
- **THEN** execute the action without another model request
#### Scenario: Animated target
- **WHEN** the target itself keeps changing and the model selects the same action again on a newer image
- **THEN** execute it once, provided that the window, focus and hit checks still hold
#### Scenario: Application-driven window change
- **WHEN** an application opens a window or moves focus while no user input occurred and nothing was sent
- **THEN** re-observe within the retry bound and never send the previous coordinates or text to the new window
#### Scenario: Bounded re-observation
- **WHEN** the target remains unstable
- **THEN** retries SHALL be bounded, share the model budget and stop without replaying the stale action
#### Scenario: Intervention or uncertain delivery
- **WHEN** the user takes control, cancels or any part of an action may already have been sent
- **THEN** the runner SHALL NOT automatically retry the rejected action

### Requirement: Plugin integration
The plugin SHALL ship settings, a command and stdio MCP task controls without modifying ACECode.
#### Scenario: Remote task proposal
- **WHEN** a task is proposed through MCP
- **THEN** only a draft opens, without sending screenshots or injecting input

### Requirement: Single composer
The main surface SHALL show only the editable capsule and its inline action. Model and mode belong to settings.
#### Scenario: Idle
- **WHEN** opened without a draft
- **THEN** the user can type straight away, invoke dictation or access settings without starting capture
#### Scenario: Localized idle composer
- **WHEN** the composer opens or resets to its idle hint
- **THEN** the visible hint and accessible input name SHALL follow the Windows UI language using Chinese for Chinese locales and English as the fallback
- **AND** both translations SHALL fit within the composer
#### Scenario: Click a marked target
- **WHEN** the user clicks the active guide target
- **THEN** ACEDive can observe the updated display and continue without opening a separate panel
#### Scenario: Display mapping
- **WHEN** capturing a display with a nonzero desktop origin
- **THEN** the pointer maps to the observed screen and never uses an unrelated screen as fallback
#### Scenario: Voice and screen drawing
- **WHEN** the user chooses voice input
- **THEN** the ACEDive icon and a compact stop control SHALL distinguish listening from work, with bounded multi-item annotations at image coordinates
- **AND** ending voice mode SHALL release recognition resources and discard late results

### Requirement: Voice startup waits for audio
The companion SHALL keep the composer open with a spinner in the microphone button until the recognition engine signals live audio.
#### Scenario: Waiting for speech initialization
- **WHEN** the user clicks the microphone and the audio stream is not ready
- **THEN** the input remains visible with an animated, cancellable microphone button and the logo stays hidden
#### Scenario: Starting and stopping
- **WHEN** the current recognizer reports that its input stream has started
- **THEN** switch from the composer to the ACEDive logo and Listening indicator
- **AND** a failed, cancelled or obsolete recognizer cannot reveal the logo or submit an utterance

### Requirement: Continuous local dictation
The speech process SHALL use the installed Silero VAD and use the selected speech engine, defaulting to local Qwen3-ASR on a configured machine. Only final nonempty speech segments SHALL start a task without further confirmation.
#### Scenario: Several sentences
- **WHEN** the user speaks twice with a clear pause
- **THEN** both utterances are segmented and transcribed in order without restarting microphone capture
#### Scenario: Silence or partial phrase
- **WHEN** silence, a short noise or a within-sentence pause is encountered
- **THEN** no independent task is dispatched for the gap or noise
#### Scenario: Interruption
- **WHEN** the user speaks during an existing task
- **THEN** the running action loop yields and the next final utterance can start directly
#### Scenario: End listening
- **WHEN** listening is stopped during startup, speech or transcription
- **THEN** microphone input stops and no late text can start a task

### Requirement: Stable movable panel
ACEDive SHALL keep the current panel visible throughout observation and pointer review.
#### Scenario: Submit typed text
- **WHEN** a typed instruction starts a task or an action needs another observation
- **THEN** the panel stays visible without a placeholder flash and the captured image excludes the panel
#### Scenario: Previous application is gone
- **WHEN** the user submits typed text and the window used before the composer has exited, closed or is no longer on the screen
- **THEN** focus moves to the visible application on top, or to the desktop, and the request is sent

#### Scenario: Failure before the first request
- **WHEN** a typed instruction fails before the model was asked
- **THEN** the reason is shown and the text then returns to the composer, unless the user has edited it since

#### Scenario: Drag the rounded edge
- **WHEN** the pointer enters the rounded rim of the composer or voice status
- **THEN** the whole rim highlights and pressing the left button allows dragging the window
- **AND** leaving the rim restores its appearance without affecting editing or button input

### Requirement: Speech preferences and recognition feedback
The plugin action and the companion context menu SHALL expose the same persisted microphone, language and transcription endpoint settings. Changing speech settings SHALL NOT require changing the visual model.
#### Scenario: Mandarin short command
- **WHEN** the user has never configured a language or selects Chinese
- **THEN** each utterance explicitly requests zh, with English and automatic detection available
- **AND** short phrases include enough context for transcription and empty responses provide feedback without dispatch
#### Scenario: Device selection
- **WHEN** a user selects an input or follows the default
- **THEN** the next session uses that device by endpoint identity, and an unavailable explicit device does not silently switch
#### Scenario: Custom endpoint
- **WHEN** a custom OpenAI-compatible transcription URL is configured
- **THEN** it receives audio only on explicit request with its own optional key, without forwarding local or visual credentials
#### Scenario: Voice test
- **WHEN** the user starts a test in speech preferences
- **THEN** allow them to check recognition without launching an agent action or screen capture

### Requirement: Quiet speech
ACEDive SHALL compensate for low input level before speech detection and before transcription without changing Windows device volume or rewriting transcripts.
#### Scenario: Soft Mandarin command
- **WHEN** the user speaks a quiet command
- **THEN** the detector receives level-adjusted frames and the recognizer receives a consistently amplified utterance, preserving its beginning and end
#### Scenario: Silence and loud input
- **WHEN** frames contain silence, steady noise, isolated clicks, or normal speech
- **THEN** silence and test noise SHALL NOT dispatch a task and gain SHALL be bounded without integer overflow
#### Scenario: Common signal path
- **WHEN** a user tests speech in settings or starts continuous dictation
- **THEN** both use the same audio processing and the input meter still reports the actual microphone level

### Requirement: Local Qwen3 speech recognition
ACEDive SHALL support local Qwen3-ASR-1.7B for continuous speech and test recognition without sending audio to a network service.
#### Scenario: Engine selection
- **WHEN** the user opens either voice settings surface on a machine with Qwen installed
- **THEN** local Qwen is the default and the user can select WhisperLocal or an existing custom endpoint
- **AND** device, language, saved custom credentials and the vision model remain independent
#### Scenario: Continuous recognition
- **WHEN** several segments arrive in a single Qwen session
- **THEN** load the model once, pass each utterance in order and submit only final nonempty transcripts
#### Scenario: Shutdown and unavailable runtime
- **WHEN** the user stops, the parent exits or inference fails
- **THEN** clean up the worker and do not route audio to any unselected engine

### Requirement: Configurable Qwen transcription
The panel and plugin SHALL share Qwen HTTP settings independently from the local pipe, Whisper endpoint and visual model.
#### Scenario: Configured HTTP endpoint
- **WHEN** the user selects Qwen HTTP
- **THEN** send WAV audio only to the configured transcription endpoint with its own model ID, language and optional credential
- **AND** do not forward any unrelated key, follow redirects or retry a failed phrase on another endpoint
#### Scenario: Managed loopback service
- **WHEN** starting the bundled service
- **THEN** reuse local Qwen weights, serialize work, bind only to loopback and support explicit shutdown

### Requirement: Live input feedback
ACEDive SHALL expose current microphone activity in listening mode and recognize irregular speech without dispatching plain silence.
#### Scenario: Quiet onset and input loss
- **WHEN** capture yields short buffers, sustained weak speech or long digital silence
- **THEN** reassemble complete frames, admit sustained speech evidence and report missing input without triggering a task

### Requirement: Speech service status and outcome feedback
The local Qwen service SHALL distinguish browser status checks from transcription and the companion SHALL keep a voice outcome visible without interrupting capture.
#### Scenario: Opening a transcription URL
- **WHEN** a browser sends GET to the service root or transcription endpoint
- **THEN** return read-only service status without a model request or disclosure of audio and transcript contents
#### Scenario: Completed voice command
- **WHEN** a voice task returns done
- **THEN** retain a short result in the active capsule until the next utterance or expiry while still listening
#### Scenario: A new command after extended idle
- **WHEN** the microphone is delivering samples but the primary detector remains weak after prolonged idle
- **THEN** refresh idle detector state and allow sustained voiced sounds that stand out from recent background to open a segment
- **AND** do not trigger on an isolated pulse, an unchanging tone, or stationary background noise

### Requirement: Account models
ACEDive SHALL sign in to the ACECode account as its own device and offer the image-capable account models beside saved profiles.
#### Scenario: Sign in
- **WHEN** the user approves the browser authorization started from the panel or the plugin settings
- **THEN** store the credentials encrypted for the current Windows user and list the account models
- **AND** never read, renew or revoke the login that belongs to ACECode
#### Scenario: Usable default
- **WHEN** the current model cannot be resolved after signing in
- **THEN** select the account default and show it, otherwise keep the existing choice
#### Scenario: Token renewal
- **WHEN** the access token expires or is refused by the model endpoint
- **THEN** renew once under a cross-process lock and resend the request once, without interrupting a renewal when the task is stopped
#### Scenario: Credential scope
- **WHEN** a request goes to any address other than the account endpoint
- **THEN** it SHALL NOT carry the account token

### Requirement: Several actions per reply
ACEDive SHALL execute up to 8 actions from one model reply in order, and SHALL check each against the current screen right before sending it.

#### Scenario: A later action no longer fits
- **WHEN** an earlier action opens a window over the next click target
- **THEN** the remaining actions are not sent and the model receives a new image with the list of executed actions

#### Scenario: User input during a batch
- **WHEN** the user moves the mouse or types between two actions
- **THEN** the task ends and no further action is sent

### Requirement: Replies on the desktop
ACEDive SHALL show answers, results and questions as text on the shared screen, and SHALL keep them out of screenshots sent to the model.

#### Scenario: Question
- **WHEN** the model asks the user something and the user starts typing
- **THEN** the question stays visible and the next request includes that exchange

### Requirement: Own pointer
While acting on the desktop, ACEDive SHALL show its own pointer at the target of each pointer action, without delaying the action, taking focus or intercepting input. Where Windows can hide the system cursor and restore it when the process ends, only the ACEDive pointer SHALL be on screen while it is out.

#### Scenario: Click
- **WHEN** a click, double click or right click is about to be sent
- **THEN** the ACEDive pointer moves to the target and marks the click once it was delivered

#### Scenario: Screenshots for the model
- **WHEN** the screen is captured for the model or for the check before an action
- **THEN** the pointer is left out, and no pointer is shown where Windows cannot leave it out

#### Scenario: End of a task
- **WHEN** the task completes, fails, is stopped or waits for the user
- **THEN** the pointer disappears, and the system cursor is visible again with the look the user chose

#### Scenario: One pointer on screen
- **WHEN** the ACEDive pointer is out
- **THEN** the system cursor is hidden, and at the end it returns to where the user left it

#### Scenario: The user takes the mouse
- **WHEN** the user moves the mouse while the pointer is out
- **THEN** the system cursor is shown at once, is not moved by ACEDive, and stays visible for the rest of the task

#### Scenario: The program ends early
- **WHEN** ACEDive exits or is killed while the system cursor is hidden
- **THEN** Windows shows the cursor again without any cleanup by the user

### Requirement: Broad Windows support
ACEDive SHALL run on .NET Framework 4.5 and every later 4.x version, as a 32-bit or 64-bit process, without another runtime or third-party library.

#### Scenario: Older Windows
- **WHEN** Windows lacks an interface that a newer version offers
- **THEN** ACEDive uses the older equivalent or leaves out that display feature, and clicks still land on the reviewed physical pixel

#### Scenario: 32-bit Windows
- **WHEN** the user starts dictation on 32-bit Windows
- **THEN** ACEDive explains that voice needs 64-bit Windows, and everything else keeps working

#### Scenario: Upgrade
- **WHEN** a user of 0.7.1 starts this version
- **THEN** the login, preferences and speech settings are kept

#### Scenario: Malformed model reply
- **WHEN** a reply has duplicate names, fractional coordinates or any invalid step
- **THEN** the whole reply is refused and nothing is sent
