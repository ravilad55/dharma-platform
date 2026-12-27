/** For a message above a form that is longer than the screen: the button that caused it is at the end. */
export function bringIntoView(element: HTMLElement | null) {
  // Missing in the DOM of the tests.
  if (element && "scrollIntoView" in element) element.scrollIntoView({ block: "center" });
}
