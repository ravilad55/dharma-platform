# Answers of the real customer API

Test environment, invented data, long lists cut. The traceId changes with every request.

## List with a PIN code

`GET /api/v1/food/outlets?pin=560001&pageSize=2` → **200**, `Cache-Control: max-age=30, private`, `application/json; charset=utf-8`

```json
{
 "items": [
  {
   "id": "82564686-4a3a-41b9-82ea-98e92bb467bf",
   "name": "Example Bhojanalay",
   "kind": "restaurant",
   "description": "Home-style thalis, freshly cooked.",
   "area": {
    "city": "Pune",
    "state": "Maharashtra"
   },
   "services": {
    "dineIn": true,
    "takeaway": true,
    "delivery": true
   },
   "opening": {
    "isOpen": true,
    "closesAt": null,
    "opensAt": null
   },
   "takeaway": "available",
   "delivery": "pin_not_served"
  },
  {
   "id": "35966b86-f3a7-4a86-9249-f5a2f92490c1",
   "name": "Example Cloud Kitchen",
   "kind": "cloud_kitchen",
   "description": "Bowls and snacks.",
   "area": {
    "city": "Pune",
    "state": "Maharashtra"
   },
   "services": {
    "dineIn": false,
    "takeaway": true,
    "delivery": true
   },
   "opening": {
    "isOpen": true,
    "closesAt": null,
    "opensAt": null
   },
   "takeaway": "available",
   "delivery": "available"
  }
 ],
 "page": 1,
 "pageSize": 2,
 "totalCount": 24
}
```

## Restaurant

`GET /api/v1/food/outlets/82564686-4a3a-41b9-82ea-98e92bb467bf` → **200**, `Cache-Control: max-age=30, private`, `application/json; charset=utf-8`

```json
{
 "id": "82564686-4a3a-41b9-82ea-98e92bb467bf",
 "name": "Example Bhojanalay",
 "kind": "restaurant",
 "description": "Home-style thalis, freshly cooked.",
 "area": {
  "city": "Pune",
  "state": "Maharashtra"
 },
 "address": {
  "line1": "7 Private Lane",
  "line2": "Behind the temple",
  "postalCode": "411038"
 },
 "services": {
  "dineIn": true,
  "takeaway": true,
  "delivery": true
 },
 "opening": {
  "isOpen": true,
  "closesAt": null,
  "opensAt": null
 },
 "hours": [
  {
   "day": "sunday",
   "opensAt": "00:00",
   "closesAt": "00:00"
  },
  {
   "day": "monday",
   "opensAt": "00:00",
   "closesAt": "00:00"
  },
  "… 5 more"
 ],
 "timeZone": "Asia/Kolkata",
 "closure": null,
 "takeaway": "available",
 "delivery": "pin_required",
 "fssaiNumber": "10012345678901"
}
```

## Cloud kitchen: no street, no PIN code of its own

`GET /api/v1/food/outlets/35966b86-f3a7-4a86-9249-f5a2f92490c1` → **200**, `Cache-Control: max-age=30, private`, `application/json; charset=utf-8`

```json
{
 "id": "35966b86-f3a7-4a86-9249-f5a2f92490c1",
 "name": "Example Cloud Kitchen",
 "kind": "cloud_kitchen",
 "description": "Bowls and snacks.",
 "area": {
  "city": "Pune",
  "state": "Maharashtra"
 },
 "address": null,
 "services": {
  "dineIn": false,
  "takeaway": true,
  "delivery": true
 },
 "opening": {
  "isOpen": true,
  "closesAt": null,
  "opensAt": null
 },
 "hours": [
  {
   "day": "sunday",
   "opensAt": "00:00",
   "closesAt": "00:00"
  },
  {
   "day": "monday",
   "opensAt": "00:00",
   "closesAt": "00:00"
  },
  "… 5 more"
 ],
 "timeZone": "Asia/Kolkata",
 "closure": null,
 "takeaway": "available",
 "delivery": "pin_required",
 "fssaiNumber": "10012345678901"
}
```

## Delivery to a PIN code

`GET /api/v1/food/outlets/82564686-4a3a-41b9-82ea-98e92bb467bf/serviceability?pin=560001` → **200**, `Cache-Control: max-age=30, private`, `application/json; charset=utf-8`

```json
{
 "pin": "560001",
 "takeaway": "available",
 "delivery": "pin_not_served"
}
```

## Menu

`GET /api/v1/food/outlets/82564686-4a3a-41b9-82ea-98e92bb467bf/menu` → **200**, `Cache-Control: public, no-cache`, `application/json; charset=utf-8`

```json
{
 "outletId": "82564686-4a3a-41b9-82ea-98e92bb467bf",
 "currency": "INR",
 "categories": [
  {
   "id": "a8fa4451-b427-4a8f-9bb2-5152e1e5ef05",
   "name": "Thalis",
   "description": null,
   "items": [
    {
     "id": "51311444-ce6c-485f-a0b5-fe3d13514df8",
     "name": "Example Thali",
     "description": "Rice, dal, two vegetables and a sweet.",
     "dietaryMark": "vegetarian",
     "isSoldOut": false,
     "priceMinor": null,
     "sizes": [
      {
       "id": "78a30204-23c2-4897-95ef-a40f1b8ebb72",
       "name": "Regular",
       "priceMinor": 12000,
       "isSoldOut": false
      },
      {
       "id": "762afba4-1007-420c-a10e-e6dadb394e5e",
       "name": "Large",
       "priceMinor": 18050,
       "isSoldOut": false
      },
      "… 1 more"
     ],
     "hasAddOns": true,
     "imageUrl": "/api/v1/food/outlets/82564686-4a3a-41b9-82ea-98e92bb467bf/menu/items/51311444-ce6c-485f-a0b5-fe3d13514df8/image?v=76d644fc17ba33bf"
    },
    {
     "id": "5f4a679f-ae26-475c-91da-813c067b03f7",
     "name": "Simple Thali",
     "description": "Invented for a test",
     "dietaryMark": "vegetarian",
     "isSoldOut": false,
     "priceMinor": 9000,
     "sizes": [],
     "hasAddOns": false,
     "imageUrl": "/api/v1/food/outlets/82564686-4a3a-41b9-82ea-98e92bb467bf/menu/items/5f4a679f-ae26-475c-91da-813c067b03f7/image?v=d46816c2758bdd59"
    },
    "… 1 more"
   ]
  },
  {
   "id": "af94e8bd-3b56-49bd-b9be-821cb234f96c",
   "name": "Rice",
   "description": null,
   "items": [
    {
     "id": "5e877df3-b326-40df-9d52-b64d41053899",
     "name": "Rice 1",
     "description": "Invented for a test, with a somewhat longer description that needs more than one line on a phone.",
     "dietaryMark": "vegetarian",
     "isSoldOut": false,
     "priceMinor": 4550,
     "sizes": [],
     "hasAddOns": false,
     "imageUrl": "/api/v1/food/outlets/82564686-4a3a-41b9-82ea-98e92bb467bf/menu/items/5e877df3-b326-40df-9d52-b64d41053899/image?v=508cd2b0079f4fb0"
    },
    {
     "id": "a8242907-e098-47e7-acc3-9f60dd635cc3",
     "name": "Rice 2",
     "description": null,
     "dietaryMark": "vegetarian",
     "isSoldOut": false,
     "priceMinor": 5100,
     "sizes": [],
     "hasAddOns": false,
     "imageUrl": null
    },
    "… 6 more"
   ]
  },
  "… 4 more"
 ]
}
```

## Dish with sizes and add-ons

`GET /api/v1/food/outlets/82564686-4a3a-41b9-82ea-98e92bb467bf/menu/items/51311444-ce6c-485f-a0b5-fe3d13514df8` → **200**, `Cache-Control: public, no-cache`, `application/json; charset=utf-8`

```json
{
 "outletId": "82564686-4a3a-41b9-82ea-98e92bb467bf",
 "categoryId": "a8fa4451-b427-4a8f-9bb2-5152e1e5ef05",
 "currency": "INR",
 "dish": {
  "id": "51311444-ce6c-485f-a0b5-fe3d13514df8",
  "name": "Example Thali",
  "description": "Rice, dal, two vegetables and a sweet.",
  "dietaryMark": "vegetarian",
  "isSoldOut": false,
  "priceMinor": null,
  "sizes": [
   {
    "id": "78a30204-23c2-4897-95ef-a40f1b8ebb72",
    "name": "Regular",
    "priceMinor": 12000,
    "isSoldOut": false
   },
   {
    "id": "762afba4-1007-420c-a10e-e6dadb394e5e",
    "name": "Large",
    "priceMinor": 18050,
    "isSoldOut": false
   },
   "… 1 more"
  ],
  "hasAddOns": true,
  "imageUrl": "/api/v1/food/outlets/82564686-4a3a-41b9-82ea-98e92bb467bf/menu/items/51311444-ce6c-485f-a0b5-fe3d13514df8/image?v=76d644fc17ba33bf"
 },
 "addOnGroups": [
  {
   "id": "245f2416-fee6-4283-94e9-6e149a46414f",
   "name": "Bread",
   "minChoices": 1,
   "maxChoices": 1,
   "addOns": [
    {
     "id": "9edd3a30-10df-4767-b3bb-7cef24f6244e",
     "name": "Roti",
     "priceMinor": 0,
     "dietaryMark": "vegetarian",
     "isSoldOut": false
    },
    {
     "id": "9b507f8e-01f2-4d23-910b-4844026a7672",
     "name": "Butter Naan",
     "priceMinor": 4000,
     "dietaryMark": "vegetarian",
     "isSoldOut": false
    }
   ]
  },
  {
   "id": "b80c22b1-58f7-43f2-b77b-05e83c0e417d",
   "name": "Extras",
   "minChoices": 0,
   "maxChoices": 2,
   "addOns": [
    {
     "id": "ace7a32d-18b6-4b8c-92a9-ef056ea2a634",
     "name": "Papad",
     "priceMinor": 0,
     "dietaryMark": "vegetarian",
     "isSoldOut": false
    },
    {
     "id": "67b1aea7-a63f-4f88-a63d-82a8cd53e710",
     "name": "Pickle",
     "priceMinor": 1050,
     "dietaryMark": "vegetarian",
     "isSoldOut": false
    },
    "… 2 more"
   ]
  }
 ]
}
```

## Picture

`GET /api/v1/food/outlets/82564686-4a3a-41b9-82ea-98e92bb467bf/menu/items/51311444-ce6c-485f-a0b5-fe3d13514df8/image?v=76d644fc17ba33bf&size=small` → **200**, `Cache-Control: public, max-age=300`, `image/webp`

3016 bytes

## Wrong PIN code

`GET /api/v1/food/outlets/82564686-4a3a-41b9-82ea-98e92bb467bf/serviceability?pin=012345` → **400**, `Cache-Control: None`, `application/problem+json; charset=utf-8`

```json
{
 "title": "One or more validation errors occurred.",
 "status": 400,
 "instance": "/api/v1/food/outlets/82564686-4a3a-41b9-82ea-98e92bb467bf/serviceability",
 "errors": {
  "pin": [
   "A PIN code has 6 digits and does not start with 0."
  ]
 }
}
```

## Unknown or hidden outlet

`GET /api/v1/food/outlets/00000000-0000-0000-0000-000000000001` → **404**, `Cache-Control: no-store`, `application/problem+json; charset=utf-8`

```json
{
 "type": "https://api.dharma.local/problems/outlet_not_found",
 "title": "Outlet not found",
 "status": 404,
 "detail": "This restaurant or kitchen is not available.",
 "instance": "/api/v1/food/outlets/00000000-0000-0000-0000-000000000001",
 "code": "outlet_not_found",
 "traceId": "36532193239a484f8c1102a8caf35020"
}
```
