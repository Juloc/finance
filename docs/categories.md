# Categories, merchants, transfers, refunds, splits

Part of [ARCHITECTURE.md](ARCHITECTURE.md) (old section 13). Code: `src/Finance/Categories`, `Merchants`, `Transfers`, `Collections`.

## Who decides a category

- A category the person set or a file brought is never changed by anything automatic.
- Order for every other booking (`Categorizer.Decide`, one function for ingest, re-apply and preview): the person's own rules, the contract the booking pays, learned corrections, the person's history, the built-in catalogue (public facts about companies): the chain, else the trade word in the name, else the purpose, else the card's merchant code. Nothing matching means no category. `category_source` keeps who said it (`chain`, `word`, `mcc`, `catalog` for the purpose) with `category_decided_on` (a trigger sets the day), and the booking's window says it in one sentence.
- Learning uses only what the owner set or a file brought, never what a guest set.
- A rule's empty text matches every booking; a typed IBAN is turned into a token at once.
- A default category a person deletes never comes back. A category's identity is its key, never its name; the tree is at most four levels and has no cycle. Delete only while nothing uses it; otherwise archive or merge.
- A daily job fills old bookings without a category where the answer is certain (so a new shop or chain reaches the history too), and the person can take that run back. A linked transfer is never touched.
- AI only proposes (weekly for those who asked); the person takes a proposal.

## Shops by their name

- The trade words of a name are one table (`Categories/ShopWords`): a word may end a longer one (`Stadtapotheke`, not `Bäckereitechnik`), umlauts read either way, and a company that sells to a trade, two trades that disagree or a person (first name beside a surname word, or a booking from an account with no card) stay open.

- Chains are a hand list in `Categories/Catalog` and `Categories/Data/chains.tsv`, made by `scripts/chains.py` from the Name Suggestion Index (version in the file's head). Everyday words, surnames and names of at most three letters count only when they are the whole name.

## Merchants

- Recognition is by whole words of the normalised counterparty, the longest match first. A list of brands (`MerchantBrands`) makes a merchant once; everything else is made by the person.
- The shown name is the merchant's, else the bank's text cleaned (a card processor's `*` prefix is cut); the stored text never changes.
- "The same merchant in several spellings" and "the same payment twice" are questions on Tidy up, never done alone.

## Transfers

- A transfer is never income or spending. Two legs share an id; a transfer to an account that is not kept here has none.
- Which legs link by themselves is in [DECISIONS.md](DECISIONS.md) and `Transfers/TransferDetection.cs`; questions and the run through the history are on the page "Umbuchungen" (`/bookings/transfers`).
- Linked by itself only when there is evidence (the other account's IBAN token, or a pair the person confirmed before) and each side has exactly one best partner; days apart at most 3 (7 for a confirmed pair). Without evidence it is only offered for review. Pending rows are never paired.
- PayPal: the bank debit and the PayPal row are evidence for each other; "pay in 30 days" purchases are matched with a debit 4 to 45 days later (`PayLater`).
- Unlinking keeps the learned rules; a rule without a target marks later rows again until it is deleted.

## Refunds and splits

- A refund is a plus booking pointing at an outgoing one of the same currency. It lowers the spending of that category; a figure is never below 0.
- A split's lines add up to the booking to the cent (at least two, at most 50). Sums read the lines, never the booking. Lines are the person's: no automatic step writes them.
- A booking can be in several collections, so sums are never added across collections.
