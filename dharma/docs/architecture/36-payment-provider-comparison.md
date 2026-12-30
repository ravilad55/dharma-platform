# 36 Comparison of Payment Providers for India

**Status on 2026-12-29: a basis for the decision of the product owner. No provider is chosen,** no account was created and no sandbox was used. Everything here comes from public pages of the providers, read on
28 December 2026. Prices, licences and limits must be confirmed by the provider in writing before a contract.

## Recommendation

**Razorpay first, Cashfree as the second offer.** Both fit the contract in [35](35-food-payments.md) §3 without a change of the design. Ask both for a written offer, because fees are negotiable and the rules for paying
out to outlets differ.

Razorpay is ahead for four technical reasons: creating a payment twice safely is documented, notifications are repeated for 24 hours and have a unique id, the package for Expo is official, and paying outlets directly is
a documented product.

## What the design needs

| | Razorpay | Cashfree | PhonePe | PayU | Stripe |
|---|---|---|---|---|---|
| Open to new Indian businesses | Yes | Yes | Yes | Yes | **By invitation only** |
| UPI, cards, net banking | Yes | Yes | Yes | Not checked | UPI not confirmed |
| Creating twice gives one payment | Yes, with `receipt` and `unique_receipt` | Own order id possible; idempotency not confirmed | Own order id; not confirmed | Own transaction id; not confirmed | Not checked |
| Server can ask for the state | Yes | Yes | Yes | Yes, recommended after each notification | Not checked |
| Notification is signed | HMAC over the body | HMAC over time and body | **Fixed value, not over the body** | Hash over some fields | Not checked |
| Protection against replay | Unique event id; no signed time | Signed time, 5 minutes recommended | None in the notification | None found | Not checked |
| Repeats a failed notification | For 24 hours, then switches it off | 3 times by default, up to 10; off after more than 5 failures in a row | Not found | Not found | Not checked |
| Must be answered within | 5 seconds | Not found | Not found | Not found | Not checked |
| Package for React Native with Expo | Official, needs a development build | Official, needs a development build | Its own pages contradict each other | Exists; **its example builds the hash with the secret in the app** | Not checked |
| Needs data of the customer | Not required for an order | Its examples send a phone number; placeholders are allowed | Not found | Not checked | Not checked |

Dharma does not depend on the weak points in the notifications: it asks the provider each time, so a forged or repeated notification cannot make an order paid.

## Money

| | Published fee | Reaches the bank account |
|---|---|---|
| Razorpay | 2 % and 18 % GST on the fee; no fixed costs | 2 working days after the payment |
| Cashfree | 1.95 % on its home page | 1 or 2 working days, depending on the contract |
| PhonePe | 1.99 %, called a limited offer | Not found |
| PayU, Stripe | Not found | Not found |

Example for an order of ₹500 at 2 %: ₹10.00 fee and ₹1.80 GST.

## Open questions for the product owner

1. **Who receives the money?** If Dharma collects it for the outlets and pays them later, the rules of the Reserve Bank of India for payment aggregators matter. Razorpay offers "Route" for paying sellers directly. An adviser
   must confirm the model before a contract. This decides more than the fee does.
2. **Licence.** The provider must be on the list of authorised online payment aggregators of the Reserve Bank of India. I found reports of a final authorisation for Razorpay and PayU. For Cashfree and PhonePe I found only
   older lists with a preliminary one. Check the list on the day of the decision.
3. **Stripe.** Older documents name it. New Indian businesses need an invitation, so it is not realistic today.

## After the decision

1. The product owner opens the account and hands over **sandbox** credentials only, through the store for secrets.
2. Build the adapter in `Dharma.Payment.Infrastructure`.
3. Run the cases of phase 4D against the sandbox: success, failure, timeout, repeated, late and mixed-up notifications, wrong signature.
4. Measure how long answers take, and check what the provider says about a payment that the customer gave up.
5. Correct the documents that name Stripe.

## Sources

- Razorpay: [webhooks](https://razorpay.com/docs/webhooks), [best practices](https://razorpay.com/docs/webhooks/best-practices), [validation](https://razorpay.com/docs/webhooks/validate-test),
  [errors and repeated requests](https://razorpay.com/docs/api/error-handling), [pricing](https://razorpay.com/pricing.md), [settlements](https://razorpay.com/docs/payments/settlements/faqs),
  [React Native](https://github.com/razorpay/react-native-razorpay), [Route](https://razorpay.com/docs/payments/route/?preferred-country=IN)
- Cashfree: [signature](https://www.cashfree.com/docs/payments/online/webhooks/signature-verification), [reliability](https://www.cashfree.com/docs/api-reference/webhooks/reliability-and-operations),
  [create an order](https://www.cashfree.com/docs/api-reference/payments/latest/orders/create-order), [settlements](https://www.cashfree.com/docs/help/payments/settlements/settlements),
  [React Native](https://www.cashfree.com/docs/payments/online/mobile/react-native), [home page](https://www.cashfree.com/)
- PhonePe: [webhook](https://developer.phonepe.com/payment-gateway/website-integration/standard-checkout/api-integration/api-reference/webhook), [FAQ](https://developer.phonepe.com/payment-gateway/general-faqs),
  [pricing](https://www.phonepe.com/business-solutions/payment-gateway/pricing/)
- PayU: [verify a payment](https://docs.payu.in/reference/verify_payment_api), [React Native](https://docs.payu.in/docs/reactnative-coresdk-web-services),
  [approval by the Reserve Bank of India](https://www.business-standard.com/finance/news/payu-secures-final-rbi-approval-as-online-payment-aggregator-125051301470_1.html)
- Stripe: [accounts in India](https://support.stripe.com/questions/stripe-accounts-are-invite-only-in-india)
- Reserve Bank of India: [status of applications](https://website.rbi.org.in/web/rbi/payment-and-settlements/other-links/information-useful-to-banks-fis/status-of-applications-received-from-online-payment-aggregators-pas-under-payment-and-settlement-systems-act-2007),
  [list of January 2025](https://website.rbi.org.in/documents/87730/39016390/PA+and+PA-CB+list-+16+01+2025.pdf)
