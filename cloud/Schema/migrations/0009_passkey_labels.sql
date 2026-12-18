-- Several passkeys for one account (#434 B2): the name a user gives each passkey, and a ceremony
-- bound to the account it adds a passkey to.
--
-- A file holds tables and nothing else (see 0001); every name says its schema. Both columns are
-- null on the rows that exist, and the release before this one writes neither: each check added
-- here holds for every row there is and for every row that release writes, and nothing is filled
-- in. Were a row to break one, the deploy's migrate step would fail whole and stop with nothing
-- changed.
--
-- The ceremony is altered first: a sign-in, an enrolment and a recovery use their ceremony and
-- then write a passkey. A deletion of an account holds its passkeys and then deletes ceremonies by
-- cascade, so it alone takes the two the other way round, and can meet this file in a deadlock,
-- in which the database ends one of the two whole; where it ends the deploy, the next deploy takes
-- this file. Each alteration takes its table's lock for as long as it reads the rows, which are
-- few.

-- A ceremony that adds a passkey to an account that has one is bound to that account, by its id,
-- and to no invitation and no recovery: the account is the database's word, never the page's. It
-- goes with the account.
-- additive gate: account.webauthn_ceremony.webauthn_ceremony_user_id_fkey: the column is new in this file, so every row the release before wrote or writes has none.
-- additive gate: account.webauthn_ceremony.webauthn_ceremony_account_binding: the column is new in this file, so every row the release before wrote or writes has none, which the check takes.
alter table account.webauthn_ceremony
    add column user_id uuid,
    add constraint webauthn_ceremony_user_id_fkey foreign key (user_id) references account.user_account (id) on delete cascade,
    add constraint webauthn_ceremony_account_binding check (user_id is null or (invitation_id is null and recovery_id is null));

-- The name the user gives a passkey, none until they give one: 1 to 60 characters, with no space
-- at either end and no control or format character. It is shown as text and goes in no log or
-- event. The bracket class below holds every code point of Unicode 17's control (Cc) and format
-- (Cf) categories, by range, each end made by chr() of its number, so that the file writes no
-- backslash and no character the eye does not see: U+0001-001F and U+007F-009F (Cc; text holds
-- no U+0000), then the Cf ones, each named beside its line. They are the ones the server refuses
-- (Rune.IsControl, UnicodeCategory.Format) and the page refuses (the Unicode properties Cc and
-- Cf). The class is built for each row checked; a name is short and rarely written.
-- additive gate: account.credential.credential_label_shape: the column is new in this file, so every row the release before wrote or writes has none, which the check takes.
alter table account.credential
    add column label text,
    add constraint credential_label_shape check (
        label is null
        or (
            char_length(label) between 1 and 60
            and label = btrim(label)
            and label !~ (
                '['
                || chr(1) || '-' || chr(31)          -- U+0001-001F
                || chr(127) || '-' || chr(159)       -- U+007F-009F
                || chr(173)                          -- U+00AD
                || chr(1536) || '-' || chr(1541)     -- U+0600-0605
                || chr(1564)                         -- U+061C
                || chr(1757)                         -- U+06DD
                || chr(1807)                         -- U+070F
                || chr(2192) || '-' || chr(2193)     -- U+0890-0891
                || chr(2274)                         -- U+08E2
                || chr(6158)                         -- U+180E
                || chr(8203) || '-' || chr(8207)     -- U+200B-200F
                || chr(8234) || '-' || chr(8238)     -- U+202A-202E
                || chr(8288) || '-' || chr(8292)     -- U+2060-2064
                || chr(8294) || '-' || chr(8303)     -- U+2066-206F
                || chr(65279)                        -- U+FEFF
                || chr(65529) || '-' || chr(65531)   -- U+FFF9-FFFB
                || chr(69821)                        -- U+110BD
                || chr(69837)                        -- U+110CD
                || chr(78896) || '-' || chr(78911)   -- U+13430-1343F
                || chr(113824) || '-' || chr(113827) -- U+1BCA0-1BCA3
                || chr(119155) || '-' || chr(119162) -- U+1D173-1D17A
                || chr(917505)                       -- U+E0001
                || chr(917536) || '-' || chr(917631) -- U+E0020-E007F
                || ']'
            )
        )
    );
