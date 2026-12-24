device-frequency-prototype-name-pda-messenger-server = PDA Messenger Server
device-address-prefix-pda-messenger-server = PMS-

pda-messenger-program-name = NanoMax
pda-messenger-unknown-name = Unknown
pda-messenger-notification-header = Message from { $sender }
pda-messenger-not-delivered = Message not delivered.
pda-messenger-typing = Types something on their PDA.
pda-messenger-muted = You can't send messages.

pda-messenger-ui-status-connected = Signed in as { $name }
pda-messenger-ui-status-no-id = Insert an ID card to use the messenger.
pda-messenger-ui-status-no-server = No connection to a messenger server.
pda-messenger-ui-status-disabled = Messaging is disabled.
pda-messenger-ui-online-count = { $count } online

pda-messenger-ui-search = Search crew or chats...
pda-messenger-ui-online-header = ONLINE ({ $count })
pda-messenger-ui-no-conversations = No messages yet.
pda-messenger-ui-no-contacts = No matching contacts online.
pda-messenger-ui-select-chat = Select a contact or conversation on the left.
pda-messenger-ui-empty-chat = No messages in this chat yet. Say hello!
pda-messenger-ui-status-online = Online
pda-messenger-ui-status-offline = Offline

pda-messenger-ui-input = Type a message
pda-messenger-ui-send = Send
pda-messenger-ui-offline = { $name } is offline.
pda-messenger-ui-too-long = Message too long ({ $length }/{ $max }).

cmd-pdamute-desc = Blocks a player from sending PDA messages for the rest of the round.
cmd-pdamute-help = Usage: pdamute <player>
cmd-pdamute-success = { $player } can no longer send PDA messages.
cmd-pdamute-unchanged = { $player } is already PDA-muted.
cmd-pdamute-hint = <player>

cmd-pdaunmute-desc = Lets a PDA-muted player send PDA messages again.
cmd-pdaunmute-help = Usage: pdaunmute <player>
cmd-pdaunmute-success = { $player } can send PDA messages again.
cmd-pdaunmute-unchanged = { $player } isn't PDA-muted.

pda-messenger-image = Image
pda-messenger-ui-new-group = Create group chat
pda-messenger-ui-group-title = Group name
pda-messenger-ui-create-group = Create
pda-messenger-ui-group-create-failed = Could not create the group. Try again.
pda-messenger-ui-presence = Your status
pda-messenger-ui-presence-active = Active
pda-messenger-ui-presence-inactive = Inactive
pda-messenger-ui-presence-dnd = Do not disturb
pda-messenger-ui-find-short = Find
pda-messenger-ui-find-chat = Search this chat
pda-messenger-ui-chat-menu = Chat menu
pda-messenger-ui-attach = Attach from NanoGallery
pda-messenger-ui-back = Back
pda-messenger-ui-group-info = Group info
pda-messenger-ui-profile = Profile
pda-messenger-ui-leave-group = Leave group
pda-messenger-ui-mute = Mute notifications
pda-messenger-ui-unmute = Unmute notifications
pda-messenger-ui-profile-message = Message
pda-messenger-ui-profile-mute = Sound
pda-messenger-ui-profile-more = More
pda-messenger-ui-block = Block user
pda-messenger-ui-unblock = Unblock user
pda-messenger-ui-reaction-0 = Applause
pda-messenger-ui-reaction-1 = Heart
pda-messenger-ui-reaction-2 = Laughter
pda-messenger-ui-reaction-3 = Surprise
pda-messenger-ui-reaction-4 = Sadness
pda-messenger-ui-reaction-5 = Sigh
pda-messenger-ui-reply = Reply
pda-messenger-ui-pin = Pin
pda-messenger-ui-unpin = Unpin
pda-messenger-ui-copy-text = Copy text
pda-messenger-ui-message-selection-select = Select
pda-messenger-ui-message-selection-unmark = Deselect message
pda-messenger-ui-message-selection-count = Selected: { $count }
pda-messenger-ui-message-selection-cancel = Cancel
pda-messenger-ui-message-selection-cancel-hint = Exit selection (Esc)
pda-messenger-ui-message-selection-no-text = The selection contains no text.
pda-messenger-ui-forward = Forward
pda-messenger-ui-save-image = Save to NanoGallery
pda-messenger-ui-edit = Edit
pda-messenger-ui-delete = Delete
pda-messenger-ui-gallery-empty = No images in NanoGallery.
pda-messenger-ui-image-preview = View image
pda-messenger-ui-editing = Editing message
pda-messenger-ui-replying = Replying to a message
pda-messenger-ui-image-attached = Image attached
pda-messenger-ui-cancel-compose = Cancel reply, edit, or attachment
pda-messenger-ui-member-count = Members: { $count }
pda-messenger-ui-pinned = Pinned: { $message }
pda-messenger-ui-message-day = { $date }
pda-messenger-ui-unread-marker = Unread messages
pda-messenger-ui-reply-missing = Original message unavailable
pda-messenger-ui-edited = edited
pda-messenger-ui-choose-group-icon = Choose group icon
pda-messenger-ui-remove-group-icon = Remove group icon
pda-messenger-ui-group-icon-cargo = Cargo
pda-messenger-ui-group-icon-engineering = Engineering
pda-messenger-ui-group-icon-medical = Medical
pda-messenger-ui-group-icon-science = Science
pda-messenger-ui-group-icon-security = Security
pda-messenger-ui-group-icon-hydroponics = Hydroponics
pda-messenger-ui-group-icon-kitchen = Kitchen
pda-messenger-ui-group-icon-telecoms = Telecommunications
pda-messenger-ui-group-icon-robotics = Robotics
pda-messenger-ui-group-icon-chemistry = Chemistry
pda-messenger-ui-group-icon-library = Library
pda-messenger-ui-group-icon-arcade = Arcade
pda-messenger-ui-group-icon-bar = Bar
pda-messenger-ui-group-icon-salvage = Salvage
pda-messenger-ui-group-icon-mail = Mail
pda-messenger-ui-group-icon-arrivals = Arrivals
pda-messenger-ui-group-icon-wrench = Wrench
pda-messenger-ui-group-icon-flashlight = Flashlight
pda-messenger-ui-group-icon-guitar = Guitar
pda-messenger-ui-group-icon-die = Twenty-sided die
pda-messenger-ui-group-icon-grimoire = Grimoire
pda-messenger-ui-group-icon-clown-pda = Clown PDA
pda-messenger-ui-group-icon-mop = Mop
pda-messenger-ui-group-icon-pizza-box = Pizza box

pda-messenger-ui-blocked-message = Message from a user you blocked
pda-messenger-ui-direct-blocked = You blocked this user.
pda-messenger-ui-reveal-blocked-message = Reveal this message
pda-messenger-ui-hide-blocked-message = Hide message

pda-messenger-ui-group-member-total =
    { $count ->
        [one] { $count } member
       *[other] { $count } members
    }
pda-messenger-ui-group-members = Members
pda-messenger-ui-group-owner = Owner
pda-messenger-ui-group-members-loading = Loading members…
pda-messenger-ui-manage-group = Manage
pda-messenger-ui-group-edit-save = Save
pda-messenger-ui-group-edit-cancel = Cancel
pda-messenger-ui-group-edit-failed = Could not save group changes. Try again.
pda-messenger-ui-group-edit-waiting = Waiting for save confirmation.
pda-messenger-ui-group-add-members = Add members
pda-messenger-ui-group-add-confirm = Add
pda-messenger-ui-group-search-members = Search crew
pda-messenger-ui-group-add-capacity = Places available: { $count }
pda-messenger-ui-group-full = This group is full.
pda-messenger-ui-group-no-contacts = No eligible contacts found.
pda-messenger-ui-group-add-failed = Couldn't add the selected members.
pda-messenger-ui-group-members-added = Added to the group: { $names }
pda-messenger-ui-group-member-presence = { $total } · { $online } online

pda-messenger-ui-common-groups = Groups in common
pda-messenger-ui-common-groups-count =
    { $count ->
        [one] { $count } group in common
       *[other] { $count } groups in common
    }
pda-messenger-ui-common-groups-loading = Checking groups…
pda-messenger-ui-common-groups-empty = No groups currently in common.
