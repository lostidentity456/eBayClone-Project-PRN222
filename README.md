# CloneEbay – PRN222 project

An online marketplace (buy, sell, auctions) made with **ASP.NET Core 11 Razor Pages**, **Entity Framework Core**, **SQL Server** and **SignalR**.

## 1. Run the project

Requirements: .NET SDK 11, SQL Server (Express is OK).

1. Check the connection string in `src/CloneEbay.Web/appsettings.json` (default: `Server=.\SQLEXPRESS;Database=CloneEbayDB;Trusted_Connection=True`).
2. Run:
   ```powershell
   dotnet run --project src/CloneEbay.Web --launch-profile https
   ```
3. Open https://localhost:7052 (or http://localhost:5122).

At the first start, the app creates the database `CloneEbayDB` and adds demo data.
If you prefer to make the database with SQL scripts, run `database/01_schema.sql` (the schema from the teacher), then `database/02_extensions.sql`, and set `"Database": { "EnsureCreated": false }`.

Run the tests:
```powershell
dotnet test
```

### Demo accounts (password for all: `Demo@123`)

| E-mail | Role |
|---|---|
| buyer1@cloneebay.local, buyer2@cloneebay.local | Buyer |
| seller1@cloneebay.local (TechZone), seller2@cloneebay.local (Vintage Hub) | Verified seller |
| seller3@cloneebay.local (Starter Shop) | New seller (20 days old): selling limits |
| admin@cloneebay.local | Super admin |
| monitor@cloneebay.local | Admin – monitor (users, products, reviews) |
| support@cloneebay.local | Admin – support (disputes, returns, feedback, broadcast) |

Admin sign-in needs a 6-digit e-mail code (2FA). In Development the code is shown on the page.
E-mails are saved as HTML files in `src/CloneEbay.Web/App_Data/emails` when no SMTP server is set (`Email:SmtpHost`).
Coupons: `WELCOME10` (all products), `TECH15` (TechZone), `VASE20` (one product).

## 2. Solution structure

```
database/                 01_schema.sql (original) + 02_extensions.sql (added columns/tables)
src/CloneEbay.Data        Entities + DbContext (maps to the original table and column names)
src/CloneEbay.Services    Business logic (no web code): accounts, catalog, cart, pricing, orders,
                          payment plug-ins, shipping plug-ins, reviews, chat, disputes, seller, admin
src/CloneEbay.Web         Razor Pages, SignalR hubs, REST API (JWT), middleware, background job
tests/CloneEbay.Tests     xUnit tests (pricing, coupons, password hash, payment token...)
deploy/                   nginx (load balancer), k8s (zero-downtime), jmeter (load test)
Dockerfile, docker-compose.yml, .github/workflows/ci.yml
```

### Changes to the given schema
The original tables and columns stay the same. `02_extensions.sql` only **adds**:
- `User`: isEmailVerified, emailVerifyToken, isLocked, sellerStatus, adminLevel, createdAt
- `Product`: status (active/hidden/banned), condition, createdAt, reservePrice, buyItNowPrice, auctionStatus, winnerId
- `OrderTable`: sellerId, subtotal, shippingFee, discountAmount, couponCode (one order per seller), source, paymentDueAt, cancelReason
- `Bid.isAutomatic` (a bid that the system placed for a bidder)
- `Payment.transactionId`, `Review.sellerReply/isHidden`, `Message.isRead`, `Coupon.sellerId/usedCount`, `Dispute.reason/sellerResponse/createdAt`
- New tables: `Notification`, `CartItem` (server cart), `SystemFeedback` (feedback to admin),
  `ProxyBid` (secret maximum bid of each bidder), `SecondChanceOffer`, `TransactionFeedback` (feedback for each order)
- Returns and cases: new columns on `ReturnRequest` (reason code, deadlines, partial offer, return tracking, refund, outcome),
  `Dispute` ("item not received" case: deadline, escalation, outcome, refund), `Store` (return policy) and
  `OrderTable` (`deliveredAt`, `refundedAmount`)
- Seller finances: new tables `SellerLedger` (each sale, fee, refund, fee credit, payout, adjustment) and `Payout`;
  `Store.payoutSchedule`
- Selling limits: new table `SellingLimitRequest` (a seller asks for higher limits; an admin approves or rejects)
- `Feedback.score` (the teacher's `Feedback` table keeps the summary of each seller)
- Indexes for search, orders and chat.

## Auction business rules

The rules are close to eBay. The pure bidding rules are in `Services/Auctions/ProxyBidding.cs` (unit tests in
`ProxyBiddingTests.cs`). The database part is in `Services/Auctions/AuctionService.cs`.

**Bidding (proxy bidding)**
1. The bidder enters a secret **maximum**. The system bids for the bidder, one increment at a time, up to that maximum.
2. The visible price = the second-highest maximum + one increment, but never more than the highest maximum.
   The first bid opens at the start price.
3. Increments follow the eBay table: $0.05 under $1, $0.25 under $5, $0.50 under $25, $1 under $100,
   $2.50 under $250, $5 under $500, $10 under $1,000, $25 under $2,500, $50 under $5,000, then $100.
4. If two maximums are equal, the earlier bid wins.
5. The leader can raise the own maximum. This does not raise the price. The leader cannot lower it.
6. **Reserve price** (hidden): when a maximum reaches it, the price goes up to the reserve price at once.
   The page shows "Reserve met" or "Reserve not met", never the amount.
7. **Buy it now** on an auction: only before the first bid. It ends the auction at once.
   It must be at least 30% more than the start price, and more than the reserve price.
8. The seller cannot bid on the own item. After the first bid, the seller cannot change the prices, the format or the end time.
9. The bid history hides the names (for example `b***1`) and marks automatic bids.
10. Two bids on the same auction run one after the other (row lock `UPDLOCK`), also with 2 servers behind Nginx.

**End of the auction** (background job every 30 seconds, and also when somebody opens the item page)
- No bids: status `NoBids`. The seller can relist.
- Highest maximum below the reserve: status `ReserveNotMet`. Nobody wins. The seller can send a second chance offer or relist.
- Else the highest bidder wins at the current price. The system makes the order at once (`source = Auction`),
  reserves the stock and sends e-mails. Each auction closes only once, also with more than one server.

**Payment and unpaid items**
- The winner must pay in **4 days** (`Auction:PaymentDays`). The winner chooses the address (this sets the shipping fee)
  and PayPal or cash on delivery on the order page.
- The buyer cannot cancel an auction order: winning is a contract to buy.
- Not paid in time: the order is cancelled with the reason "Unpaid item", the stock comes back, and the buyer gets an
  **unpaid item strike**. With **2 strikes in 12 months** (`Auction:MaxUnpaidStrikes`) the user cannot bid or buy auctions.
- Cart orders (not auctions) still wait only 30 minutes for online payment.

**Second chance offer and relist** (Seller hub > Auctions)
- After an unpaid item or a reserve not met, the seller can offer the item to another bidder, for that bidder's maximum bid.
  The offer lasts 1, 3, 5 or 7 days. One open offer at a time; each bidder gets one offer only.
- The bidder accepts or declines in **My bids**. Accept makes an order (`source = SecondChance`) with the same payment rules.
- **Relist** makes a new auction from an unsold one (1–10 days). The old listing keeps its history.

**Not done yet (eBay has them):** bid retraction, extra seller rules for buyers (for example "no buyers with strikes"),
the "unpaid item" case that the seller opens by hand, and automatic relist.

## Feedback business rules

eBay keeps two different things apart, and so does this project:
- **Product reviews** (`Review` table, 1–5 stars) describe the *product*.
- **Transaction feedback** (`TransactionFeedback` table) describes the *transaction* with a member. The seller
  reputation comes only from transaction feedback. The teacher's `Feedback` table keeps the seller summary.

The pure rules are in `Services/Feedbacks/FeedbackRules.cs` (unit tests in `FeedbackRulesTests.cs`).
The database part is in `Services/Feedbacks/FeedbackService.cs`.

**Leaving feedback**
1. One feedback for each order and each side. Time limit: **60 days** after the order (`Feedback:WindowDays`).
2. The **buyer** can rate after the seller ships the order: positive, neutral or negative, plus a comment (max. 500 characters).
3. The buyer also gives **detailed seller ratings** (1–5 stars): accurate description, communication, shipping time,
   shipping charges. They are private: only the averages are public. Free shipping always gets 5 stars for shipping charges.
4. The **seller** can rate the buyer after payment, but **only positive** (eBay rule: sellers cannot threaten buyers with bad feedback).
5. A cancelled order cannot get feedback.

**Score and positive %**
- **Score** = positive ratings − negative ratings (neutral = 0), from all time, as a buyer and as a seller.
- The same member counts **only once per calendar week** for each kind of rating, so that many small orders from
  one friend cannot push the score up.
- **Positive feedback %** = positive ÷ (positive + negative), from the **last 12 months**.
- The profile shows a table for 1, 6 and 12 months, the detailed seller ratings and a **star** for the score level:
  yellow from 10, blue from 50, turquoise from 100, purple from 500, red from 1,000, green from 5,000, shooting star from 10,000.
- Feedback that an admin removed, and feedback from **locked** users, does not count. When an admin locks or unlocks a user,
  the summaries of the sellers that this user rated are calculated again.

**Reply, revision and removal**
- The member who received the feedback can **reply once**, in public.
- For a neutral or negative rating, the seller can **ask the buyer once to revise** it, in the first **30 days**,
  with a reason. Maximum **5 requests in 12 months** for each seller. The buyer has **10 days** to answer and can only make
  the rating better. The buyer does not have to change it.
- An admin (monitor or super level) can **remove** feedback that breaks the rules, with a reason (Admin > Transaction feedback).
  This goes into the encrypted audit log.

**Pages:** order page (buyer and seller), My orders ("Leave feedback" button), Seller hub > Feedback,
public profile `/Members/Feedback/{id}` (link from the seller name on products and stores), Admin > Transaction feedback.

**Not done yet (eBay has them):** feedback for each item of a multi-item order (here: one feedback for each order),
automatic removal of feedback when an eBay case is decided for the seller, and the follow-up comment of the buyer.

## Returns and cases business rules

This follows the eBay **money back guarantee**. The pure rules are in `Services/Cases/CaseRules.cs`
(unit tests in `CaseRulesTests.cs`). The database part is in `Services/Cases/CaseService.cs`.
All time limits are in `appsettings.json` → `Cases`.

**Return policy of the seller** (Seller hub > Store profile, shown on each product page)
- Returns for a change of mind: yes or no. Return time: **30 or 60 days after delivery**.
  Who pays the return shipping for a change of mind: the buyer or the seller.
- A "not as described" problem (damaged, does not work, wrong item, not as described) is **always** covered,
  also when the seller says "no returns": **30 days after delivery** (or longer, if the seller policy is longer).
  For these reasons the **seller always pays** the return shipping.

**Return** (`ReturnRequest` table)
1. The buyer opens a return from the order (only after delivery), with a reason and a text.
2. The seller has **3 business days** (Monday to Friday) to answer:
   - accept the return: the buyer must send the item back in **5 business days** (simulated return tracking), or
   - offer a **partial refund** once (the buyer keeps the item; the buyer can accept or decline), or
   - give a **full refund** at once (the buyer keeps the item).
3. When the item is back (the seller clicks "received", or the simulated tracking arrives after 3 days),
   the seller must refund in **2 business days**. Then the order becomes "Returned" and the stock comes back.
4. If the seller misses a deadline, the buyer can **ask CloneEbay to step in**. If the item came back damaged or used,
   the seller can also ask. An admin decides (refund or no refund) with a reason.
5. The buyer can cancel the return before sending the item. If the buyer does not send it in time, the return closes.
   If nobody asks for help in 30 days after a missed deadline, the return closes.

**Item not received case** (`Dispute` table)
1. The buyer can open it only **after the expected delivery date**, and at most 30 days after it.
2. The seller has **3 business days** to give tracking (it is added to the answer automatically) or to refund.
3. After the deadline the buyer can ask CloneEbay to step in. The admin page suggests a decision:
   **tracking that shows delivery protects the seller**; no tracking or no delivery means a refund for the buyer.
4. The buyer can close the case when the item arrives.

**Common rules**
- One open return or case for each order.
- Refunds create a refund payment row (negative amount, status "Refunded") and update `OrderTable.refundedAmount`.
  Never more than the money that was paid. Unpaid cash on delivery has nothing to refund.
  Revenue in the reports subtracts refunds.
- An admin decision for the buyer counts against the seller ("cases closed without seller resolution",
  last 12 months, shown in `/Cases`). Each decision and each refund goes into the encrypted audit log.
- A background job (every 30 seconds, with the auction job) handles the time rules.

**Pages:** order page ("Return or report a problem"), `/Cases` (my purchases and my sales), `/Cases/Return/{id}`,
`/Cases/NotReceived/{id}`, Seller hub > Store profile (policy), Admin > Returns & cases.

**Not done yet (eBay has them):** photos with a return, real return labels from a carrier, automatic refund when the
seller does not answer, removal of negative feedback after a case decided for the seller, and seller protection rules for
high-value items (signature on delivery).

## Seller balance and fees business rules

This follows eBay "managed payments". The pure rules are in `Services/Finance/FeeRules.cs`
(unit tests in `FeeRulesTests.cs`). The database part is in `Services/Finance/FinanceService.cs`.
All values are in `appsettings.json` → `Fees`.

**Ledger.** Each money movement of a seller is one row in `SellerLedger`: + sale, − final value fee, − order fee,
− refund, + fee credit, − insertion fee, − payout, +/− admin adjustment. The balance is the sum.
A background job (every 30 seconds) builds the ledger **from the orders**. So no payment path needs extra code,
and the job can run many times: each row has a unique source key (for example `sale:12`), and the job for one
seller runs under a row lock on that seller (`UPDLOCK`), inside a transaction.

**Fees**
1. **Final value fee** on the total amount of the sale (items + shipping, after the coupon), by category:
   Electronics 9%, Fashion 15%, Books 15.3%, Motors Parts 12.35%, other categories 13.6%.
   The part of one sale above $7,500 pays only 2.35%.
2. **Fixed fee for each order:** $0.30 for an order of $10 or less, else $0.40.
3. **Seller level** (last 12 months) changes the rate:
   - **Below standard** (2 or more cases decided against the seller, and more than 2% of sales): +6 percentage points.
   - **Top rated** (100+ sales, $1,000+, no cases against the seller, 98%+ positive feedback): 10% off.
   The rate is fixed at the time of the sale.
4. **Insertion fee:** 250 free listings each calendar month, then $0.35 for each new listing.
5. **After a refund**, the seller gets back the same part of the final value fee (a partial refund gives a partial credit).
   The fixed order fee does not come back. A cancelled or failed order that was paid counts as a full refund.

**Holds and balance**
- The money of a sale is **on hold** while the order has an open return or case.
- **New sellers** (account younger than 90 days, or fewer than 25 delivered orders): the money waits until
  3 days after delivery, at most 30 days after the payment.
- Fees, refunds and payouts always count at once. So a refund after a payout can make the available balance
  **negative**: the seller page shows the debt, payouts stop, and the next sales pay it first.

**Payouts** (simulated bank transfer)
- Schedule: **daily**, or **weekly on Tuesday** (Seller hub > Payments). Minimum $1.
- "Pay out now" sends the available money at once (eBay "on-demand payout").
- Each payout is a `Payout` row and a ledger row, goes into the encrypted audit log, and sends a notification.
- A super admin can add a balance **adjustment** with a reason (audit log, the seller gets a notification).

**Pages:** Seller hub > Payments (`/Seller/Finances`: balance, holds, level, schedule, transactions, payouts, fee table),
the money panel on each seller order page, the fee estimate on the listing form, Admin > Fees & payouts
(`/Admin/Finances`: fee income for each month, seller balances, adjustments).
Revenue in the seller and admin reports subtracts refunds.

**Not done yet (eBay has them):** promoted listings fees, international fees, taxes collected by the platform,
charging the seller's card when the balance stays negative, and payout to a real bank account.

## Limits for new sellers business rules

Code: `CloneEbay.Services/Limits/LimitRules.cs` (pure rules, unit tests in `LimitRulesTests.cs`) and
`LimitService.cs`. The feedback, request and cooldown numbers are in `appsettings.json` > `Limits`;
the levels are in `LimitOptions.Tiers`.

**What counts.** Each month a seller has an item limit and a value limit. The usage is
the **active listings now** (stock × price; an auction is 1 item at its "Buy it now" price or start price)
**plus the items sold this calendar month**.

**Levels**

| Level | Items | Value | Needs |
|---|---|---|---|
| New seller | 10 | $500 | start |
| Growing | 25 | $2,000 | account 30 days, 3 delivered orders |
| Established | 100 | $10,000 | account 60 days, 10 delivered orders |
| No limits | – | – | account 90 days, 20 delivered orders |

- A "below standard" seller (see the fees section) stays at **New seller**.
- A seller with a case decided against them, or with less than **95%** positive feedback, cannot go above **Growing**.
- "Buy it now" on an auction needs a feedback score of **10**, or the **Established** level.

**Where the limits are checked:** save a listing, change stock (Inventory page), show a hidden listing, relist an auction.
Each check and its save run in one transaction with a row lock on the seller (`UPDLOCK`), so two changes at the same time
cannot pass the limit together. A change that does not make the usage bigger (for example a lower price) is always allowed.

**Ask for higher limits** (Seller hub > Selling limits)
- The account must be **14 days** old. Only one request can wait at a time. After a rejection, the seller waits **30 days**.
- The request must be higher than the current limits and needs a reason of at least 20 characters.
- An admin (support level) approves the amounts, approves less, or rejects with a reason (Admin > Selling limits).
  Each decision goes into the encrypted audit log, and the seller gets a notification and an e-mail.
- An approved request raises each limit to the larger of the level and the approved amount.

**Pages:** Seller hub > Selling limits (`/Seller/Limits`: usage bars, levels, request form, history), a card on the seller
dashboard, a note on the listing form, Admin > Selling limits (`/Admin/Limits`).
Demo: `seller3@cloneebay.local` (Starter Shop) is 20 days old and has 7 items worth $330.

**Not done yet (eBay has them):** limits for each category, identity checks (phone, bank account) that raise limits,
and limits that go down after a lot of returns.

## 3. Requirements → where they are

### Group 1 – Buyer
| Requirement | Where |
|---|---|
| Register (e-mail, password, e-mail confirmation) | `/Account/Register`, `/Account/VerifyEmail`, `AccountService` |
| Sign in / out, update profile, avatar, password | `/Account/Login`, `/Account/Profile` |
| Product list: paging, filter by category, price, condition, format, sort | `/Products`, `CatalogService.SearchAsync` |
| Product details: images, description, seller, reviews, average rating | `/Products/Details/{id}` |
| Cart local & server | Guest cart in a cookie (`LocalCart`), server cart in `CartItem`; merged at sign-in |
| Place order, many addresses + default | `/Checkout`, `/Account/Addresses` |
| Payment PayPal (simulated) / COD | `PayPalSimulatorGateway`, `CodGateway`, `/Payment/PayPalSandbox` |
| Order history, status, details | `/Orders`, `/Orders/Details/{id}` (status timeline) |
| Return request | Order details → "Return or report a problem" (`/Cases/Open`), then `/Cases/Return/{id}`; see "Returns and cases business rules" |
| Review (stars + comment) | After delivery, on the order page or product page |
| Coupon | Checkout coupon box (`Pricing.Discount`) |
| System notifications (orders, promotions, feedback) | `/Notifications` + real-time toast (SignalR) |
| Security | PBKDF2 password hash, cookie auth + JWT for API, antiforgery on all forms, HTTPS/HSTS, security headers |
| Fast pages | `AsNoTracking`, projections, indexes, category cache, response compression |
| Responsive | Bootstrap 5 layout, mobile chat view |
| Logs, client vs server errors | Serilog `logs/app-*.log`, 4xx = Warning "client", 5xx = Error "server", Request ID on the error page |

### Group 2 – Seller
| Requirement | Where |
|---|---|
| Switch to seller mode (verified only) | `/Account/BecomeSeller` → admin approves → "Selling" menu |
| Store profile (name, banner, description) | `/Seller/Store`, public page `/Stores/Details/{id}` |
| List products, upload images | `/Seller/Products/Edit` (file type + signature + size check) |
| Edit / hide / delete | `/Seller/Products` (a product in orders is hidden, not deleted) |
| Inventory | `/Seller/Inventory`, low-stock filter; stock is reserved atomically at checkout |
| Coupons per product | `/Seller/Coupons` |
| Confirm order, print shipping label | `/Seller/Orders/Details/{id}`, `/Seller/Orders/Label/{id}` |
| Update status delivered / failed | Same page (or carrier webhook) |
| See reviews, reply | `/Seller/Reviews` |
| Send feedback to the system | `/Feedback` |
| Sales report by week / month | `/Seller/Reports` |
| Disputes on sold orders | `/Cases` ("My sales"), answer on `/Cases/Return/{id}` and `/Cases/NotReceived/{id}` |
| Anti-spam | Rate limit policy `listing` on the product form; global per-user/IP limit; Google reCAPTCHA v2 on sign-up and on new listings (`CaptchaVerifier`, `Captcha` settings; Development uses Google's test keys) |
| Fast dashboard | Aggregate queries only (`SellerService.DashboardAsync`) |

### Group 3 – Admin
| Requirement | Where |
|---|---|
| Dashboard (users, products, orders) | `/Admin` |
| Users: approve, lock / unlock | `/Admin/Users` (lock takes effect within 30 s, see `UserSessionValidator`) |
| Products: hide / delete violations | `/Admin/Products` |
| All orders | `/Admin/Orders` |
| Statistics by day / month / quarter | `/Admin/Stats` |
| Reviews + feedback monitoring, seller reputation | `/Admin/Reviews`, `/Admin/Feedback` |
| Disputes and returns | `/Admin/Cases` (only escalated cases need a decision) |
| E-mail / notification to all users | `/Admin/Broadcast` |
| Internal IP or 2FA | `AdminAccessMiddleware` + e-mail code at sign-in (`Admin:RequireTwoFactor`, `Admin:InternalNetworks`) |
| Admin roles | `super`, `monitor`, `support` (policies in `Program.cs`) |
| Sensitive log, encrypted | `SecureAuditLog` → `logs/secure/*.log`, encrypted with Data Protection; read at `/Admin/AuditLog` |

### Group 4 – Payment & shipping
| Requirement | Where |
|---|---|
| Payment module (PayPal sim, COD), plug-in | `IPaymentGateway` – add a class and register it |
| Shipping fee by area | `Pricing.ShippingFee` (big VN city $2, VN $3.5, Asia $8, world $15, free from $100) |
| Carrier API (simulated), tracking number | `IShippingProvider` / `SimulatedCarrierProvider` |
| Retry when the carrier fails | `ShippingService` (4 tries, exponential back-off, logged) |
| E-mail on payment and on status change | `OrderService` → `IEmailSender` |
| Auto-cancel unpaid orders | `OrderTimeoutWorker` (every minute, `Payment:PendingTimeoutMinutes`) |
| Total = items + shipping − coupon | `Pricing.Calculate` (unit tested) |
| Auth token & secret key | Payment token signed with HMAC-SHA256 (`Payment:SecretKey`); carrier webhook needs `X-Api-Key` |
| Payment < 2 s | Capture is one DB round trip; time is logged with the transaction ID |
| Log transaction ID and errors | Serilog + secure audit log |

### Group 5 – Chat, reviews, disputes
| Requirement | Where |
|---|---|
| Real-time chat buyer ↔ seller (WebSocket) | SignalR `ChatHub`, `/Chat` (typing indicator, auto-reconnect, load older messages) |
| Chat is secure | WebSocket over HTTPS; the text is **encrypted in the database** (`MessageCrypto`: ASP.NET Data Protection, AES-256 + HMAC, prefix `enc1:`). Old plain rows are encrypted at start-up. Keep the key ring (`App_Data/keys` or `DataProtection:KeyPath`): without it the messages cannot be read. |
| Chat history | `Message` table, each message logged with its ID |
| Review after delivery, average per product | `ReviewService` |
| Seller reputation from positive feedback | Transaction feedback (see "Feedback business rules"): `FeedbackService.RecalculateSellerAsync` writes the `Feedback` table; `/Members/Feedback/{id}`, `/Seller/Feedback`, `/Admin/Ratings` |
| Open a dispute (reason + text), manage sent/received | `/Cases/Open?orderId=…`, `/Cases` |
| Dispute system connected to admin | Escalated return or case → notification to all admins; decision on the case page, written to the audit log |
| No data lost on reload | Everything is saved in the database first, then pushed |

### Other requirements
| Requirement | Where |
|---|---|
| Load balance, Nginx | `docker-compose.yml` (2 app instances + Nginx, sticky for SignalR, shared key ring) |
| Rate limiting | ASP.NET Core rate limiter (global, `auth`, `listing`, `api`) + Nginx `limit_req` |
| CI/CD | `.github/workflows/ci.yml`: build + unit tests → **stack-test** (starts SQL Server + 2 app copies + Nginx, stops one copy at a time to check that Nginx fails over, OWASP ZAP scan, JMeter load test) → Docker image |
| Load test | `deploy/jmeter/loadtest.jmx` (50 users, every page < 1 s). Local: `deploy/scripts/load-test.ps1`. Result on 2026-12-16 (dev PC, 50 users, 60 s): 3,692 requests, 0 errors, average 19 ms, slowest 639 ms |
| Security test | OWASP ZAP baseline scan in the CI (report artifact `zap-report`), rules in `deploy/zap/rules.tsv`. Local (needs Docker): `deploy/scripts/security-scan.ps1` |
| Team management (Jira) | `docs/jira/cloneebay-backlog.csv` (epics, stories, open tasks) + import guide `docs/jira/README.md` |
| Zero downtime | `deploy/k8s/cloneebay.yaml` (rolling update, maxUnavailable 0, readiness `/health`) |

## 4. API (JWT)

```http
POST /api/auth/token        {"email":"buyer1@cloneebay.local","password":"Demo@123"}
GET  /api/products?q=watch&page=1
GET  /api/products/{id}
GET  /api/orders/mine       Authorization: Bearer <token>
POST /api/shipping/webhook  X-Api-Key: <Shipping:WebhookApiKey>   {"trackingNumber":"...","status":"Delivered"}
```

## 5. Before production
Change all secrets in `appsettings.json` (`Jwt:Key`, `Payment:SecretKey`, `Shipping:WebhookApiKey`), set an SMTP server, and set `Admin:ShowDevCodes` to `false`.
Turn on reCAPTCHA with real keys (`Captcha:Enabled`, `Captcha:SiteKey`, `Captcha:SecretKey` from https://www.google.com/recaptcha/admin).
Back up the Data Protection key ring: chat messages and the audit log are encrypted with it.
